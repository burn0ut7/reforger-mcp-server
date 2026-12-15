#ifdef WORKBENCH
// JsonApiStruct member names are wire contracts.
class RST_AnimationRequest : JsonApiStruct
{
	string token, build, action, clip, records, scene, session;
	int ms;
	vector origin;

	//------------------------------------------------------------------------------------------------
	void RST_AnimationRequest()
	{
		RegV("token");
		RegV("build");
		RegV("action");
		RegV("clip");
		RegV("records");
		RegV("scene");
		RegV("session");
		RegV("ms");
		RegV("origin");
	}
}

class RST_AnimationPose : JsonApiStruct
{
	string target;
	bool solid;
	string body;
	vector position, rotation;
	float scale, terrainY, boundsMinY;
	string vehicle;
	int occupants;
	bool engineOn;
	float rpm;
	int wheels, rotors, spinningRotors;
	float secondRotorRpm;

	//------------------------------------------------------------------------------------------------
	void RST_AnimationPose()
	{
		RegV("target");
		RegV("solid");
		RegV("body");
		RegV("position");
		RegV("rotation");
		RegV("scale");
		RegV("terrainY");
		RegV("boundsMinY");
		RegV("vehicle");
		RegV("occupants");
		RegV("engineOn");
		RegV("rpm");
		RegV("wheels");
		RegV("rotors");
		RegV("spinningRotors");
		RegV("secondRotorRpm");
	}
}

class RST_AnimationResponse : JsonApiStruct
{
	string adapterBuild = "__RST_ADAPTER_BUILD__";
	string token, state, world, clip, session, problem, lastCue;
	int ms, durationMs, cueCursor, frame, errorLine;
	int particleStarts, soundStarts, effectFailures, liveSounds, liveParticles;
	float audioOutputVolume;
	vector eye, forward;
	ref array<ref RST_AnimationPose> poses = {};

	//------------------------------------------------------------------------------------------------
	void RST_AnimationResponse()
	{
		RegV("adapterBuild");
		RegV("token");
		RegV("state");
		RegV("world");
		RegV("clip");
		RegV("session");
		RegV("problem");
		RegV("lastCue");
		RegV("ms");
		RegV("durationMs");
		RegV("cueCursor");
		RegV("particleStarts");
		RegV("soundStarts");
		RegV("effectFailures");
		RegV("liveSounds");
		RegV("audioOutputVolume");
		RegV("liveParticles");
		RegV("frame");
		RegV("errorLine");
		RegV("eye");
		RegV("forward");
		RegV("poses");
	}
}

class RST_Animation : NetApiHandler
{
	protected static ref RST_AnimPlayer s_Player;
	protected static string s_sClip;
	protected static string s_sSession;

	//------------------------------------------------------------------------------------------------
	override JsonApiStruct GetRequest()
	{
		return new RST_AnimationRequest();
	}

	//------------------------------------------------------------------------------------------------
	protected void NativeScene(RST_AnimationRequest input, RST_AnimationResponse result)
	{
		CinematicEntity scene = CinematicEntity.Cast(GetGame().GetWorld().FindEntityByName(input.scene));
		if (!scene || scene.GetName() != input.scene)
		{
			result.state = "cinematic_missing";
			return;
		}

		switch (input.action)
		{
			case "play":
				if (scene.IsPlaying())
				{
					result.state = "already_playing";
					return;
				}
				scene.Play();
				break;
			case "pause":
				scene.Pause();
				break;
			case "stop":
				scene.Stop();
				break;
			case "status":
				break;
			default:
				result.state = "unsupported";
				return;
		}

		result.state = "inactive";
		if (scene.IsPlaying())
			result.state = "playing";
		else if (scene.Isfinished())
			result.state = "finished";
	}

	//------------------------------------------------------------------------------------------------
	override JsonApiStruct GetResponse(JsonApiStruct request)
	{
		RST_AnimationRequest input = RST_AnimationRequest.Cast(request);
		RST_AnimationResponse result = new RST_AnimationResponse();
		result.token = input.token;
		result.state = "adapter_mismatch";
		if (input.build != result.adapterBuild || input.token.IsEmpty())
			return result;

		result.state = "not_playing";
		if (!GetGame() || !GetGame().InPlayMode() || !GetGame().GetWorld())
		{
			s_Player = null;
			return result;
		}

		BaseWorld world = GetGame().GetWorld();
		result.world = GetGame().GetWorldFile();
		result.frame = world.GetFrameNumber();
		vector camera[4];
		world.GetCurrentCamera(camera);
		result.eye = camera[3];
		result.forward = camera[2];
		if (s_Player && s_Player.m_World != world)
			s_Player = null;

		// Check only the compiler output. Do not execute or retain the temporary module.
		if (input.action == "check")
		{
			result.state = "invalid_clip";
			if (input.records.IsEmpty() || input.records.Length() > 98304)
				return result;

			result.clip = input.clip;
			ScriptModule compiled = ScriptModule.CompileScript(GetGame().GetScriptModule(), input.records, result.problem, result.errorLine);
			result.state = "compile_rejected";
			if (compiled)
				result.state = "compiled";

			return result;
		}

		if (!input.scene.IsEmpty())
		{
			NativeScene(input, result);
			return result;
		}

		if (input.action == "play" || (input.action == "seek" && input.session.IsEmpty()))
		{
			result.state = "busy";
			if (s_Player)
				return result;

			result.state = "invalid_clip";
			array<string> records = {};
			input.records.Split(";", records, true);
			if (records.IsEmpty() || records.Count() > 736 || input.clip.IsEmpty())
				return result;

			RST_AnimPlayer candidate = new RST_AnimPlayer();
			foreach (string record : records)
			{
				if (!candidate.AddRecord(record))
					return result;
			}

			if (input.ms < 0 || input.ms > candidate.m_iDuration)
				return result;

			if (!candidate.Bind(input.origin))
			{
				result.state = "bind_failed";
				result.problem = candidate.m_sProblem;
				return result;
			}

			s_Player = candidate;
			s_sClip = input.clip;
			s_sSession = input.token;
			if (input.action == "play")
				s_Player.Resume();
			else
				s_Player.Seek(input.ms);
		}
		else if (input.action != "status")
		{
			result.state = "stale_session";
			if (!s_Player || input.session != s_sSession)
				return result;

			result.state = "invalid_transition";
			switch (input.action)
			{
				case "seek":
					if (!s_Player.Seek(input.ms))
						return result;
					break;
				case "pause":
					if (!s_Player.Pause())
						return result;
					break;
				case "resume":
					if (!s_Player.Resume())
						return result;
					break;
				case "replay":
					if (!s_Player.Replay())
						return result;
					break;
				case "stop":
					s_Player.Stop();
					s_Player = null;
					result.state = "stopped";
					return result;
				default:
					return result;
			}
		}

		result.state = "idle";
		if (!s_Player)
			return result;

		result.clip = s_sClip;
		result.session = s_sSession;
		result.state = s_Player.m_sState;
		result.problem = s_Player.m_sProblem;
		result.ms = s_Player.m_iTime;
		result.durationMs = s_Player.m_iDuration;
		result.cueCursor = s_Player.m_iNextCue;
		result.lastCue = s_Player.m_sLastCue;
		result.particleStarts = s_Player.m_iParticleStarts;
		result.soundStarts = s_Player.m_iSoundStarts;
		result.audioOutputVolume = AudioSystem.OutputVolume();
		result.effectFailures = s_Player.m_iEffectFailures;
		foreach (RST_AnimEffect fx : s_Player.m_aEffects)
		{
			if (!fx)
				continue;

			if (fx.m_Emitter && fx.m_Emitter.HasActiveParticles())
				result.liveParticles++;

			if (fx.m_Audio != AudioHandle.Invalid && AudioSystem.IsSoundPlayed(fx.m_Audio))
				result.liveSounds++;
		}

		foreach (RST_AnimTrack track : s_Player.m_aTracks)
		{
			if (!track.m_Entity)
			{
				result.state = "target_lost";
				result.problem = track.m_sTarget;
				continue;
			}

			result.soundStarts += track.m_iImpactStarts;
			result.effectFailures += track.m_iImpactFailures;
			RST_AnimationPose pose = new RST_AnimationPose();
			pose.target = track.m_sTarget;
			if (track.m_Vehicle && track.m_Vehicle.m_Controller)
			{
				RST_AnimVehicle replica = track.m_Vehicle;
				pose.vehicle = replica.m_sPrefab;
				foreach (RST_AnimRider rider : replica.m_aCrew)
				{
					if (rider.m_Seat && rider.m_Actor && rider.m_Seat.GetOccupant() == rider.m_Actor)
						pose.occupants++;
				}
				pose.engineOn = replica.m_Controller.IsEngineOn();
				if (replica.m_Car)
				{
					pose.wheels = replica.m_Car.WheelCount();
					pose.rpm = replica.m_Car.EngineGetRPM();
				}
				if (replica.m_Heli)
				{
					pose.rotors = replica.m_Heli.RotorCount();
					if (pose.rotors > 0)
						pose.rpm = replica.m_Heli.RotorGetRPM(0);
					if (pose.rotors > 1)
						pose.secondRotorRpm = replica.m_Heli.RotorGetRPM(1);
					for (int rotor = 0; rotor < pose.rotors; rotor++)
					{
						if (replica.m_Heli.RotorGetState(rotor) == RotorState.SPINNING)
							pose.spinningRotors++;
					}
				}
			}
			pose.solid = track.m_bSettled || track.m_bMovingBody;
			pose.body = "off";
			if (track.m_bMovingBody)
				pose.body = "moving";
			else if (track.m_bSettled)
				pose.body = "static";
			pose.position = track.m_Entity.GetOrigin();
			pose.rotation = track.m_Entity.GetYawPitchRoll();
			pose.scale = track.m_Entity.GetScale();
			pose.terrainY = world.GetSurfaceY(pose.position[0], pose.position[2]);
			vector mins, maxs;
			track.m_Entity.GetWorldBounds(mins, maxs);
			pose.boundsMinY = mins[1];
			result.poses.Insert(pose);
		}

		return result;
	}
}
#endif
