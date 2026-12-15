// Data-only animation resources. Install this file and the shared player once per addon.
[BaseContainerProps()]
class RST_Keyframe
{
	[Attribute("0", UIWidgets.EditBox, "Time in milliseconds. Keys on the same track must be strictly ordered.")]
	int m_iTime;

	[Attribute("0 0 0", UIWidgets.Coords, "Position in metres from the clip origin.")]
	vector m_vPosition;

	[Attribute("0 0 0", UIWidgets.Coords, "Yaw, pitch and roll in degrees. Use values beyond 360 for multiple turns.")]
	vector m_vRotation;

	[Attribute("1", UIWidgets.EditBox, "Uniform scale.", "0.001 1000")]
	float m_fScale;

	[Attribute("0", UIWidgets.ComboBox, "Interpolation from this key to the next.", enums: {ParamEnum("Linear", "0"), ParamEnum("Smooth", "1"), ParamEnum("Ease in", "2"), ParamEnum("Ease out", "3"), ParamEnum("Hold", "4")})]
	int m_iEase;

	[Attribute("", UIWidgets.Auto, "Engine, RPM, throttle, steering, brake, gear, clutch, handbrake. Optional impact type, surface, momentum and local XYZ in mm.")]
	ref array<int> m_aDrive;
}

[BaseContainerProps(), BaseContainerCustomStringTitleField("m_sSeat")]
class RST_SeatInterval
{
	[Attribute("", UIWidgets.EditBox, "Exact compartment name on this vehicle prefab.")]
	string m_sSeat;

	[Attribute("0", UIWidgets.EditBox, "Zero-based occurrence among compartments with the same name.", "0 255")]
	int m_iIndex;

	[Attribute("", UIWidgets.ResourceNamePicker, "Local cinematic character prefab.", "et")]
	ResourceName m_sCharacter;

	[Attribute("0", UIWidgets.EditBox, "First occupied millisecond.")]
	int m_iFrom;

	[Attribute("-1", UIWidgets.EditBox, "First unoccupied millisecond. -1 keeps the occupant through the final pose.")]
	int m_iUntil;
}

[BaseContainerProps(), BaseContainerCustomStringTitleField("m_sTarget")]
class RST_ObjectTrack
{
	[Attribute("", UIWidgets.EditBox, "Unique track label. Without a mesh use the exact name of a local nonphysical world entity.")]
	string m_sTarget;

	[Attribute("", UIWidgets.ResourceNamePicker, "Optional spawned model. Collision requires embedded geometry.", "xob")]
	ResourceName m_sMesh;

	[Attribute("", UIWidgets.ResourceNamePicker, "Optional complete vehicle prefab. Leave mesh empty for a vehicle.", "et")]
	ResourceName m_sVehicle;

	[Attribute("0", UIWidgets.ComboBox, "Engine during real-time vehicle playback.", enums: {ParamEnum("Recorded or on", "0"), ParamEnum("Force on", "1"), ParamEnum("Force off", "2")})]
	int m_iEngine;

	[Attribute("0", UIWidgets.ComboBox, "Override the clip mode for this spawned mesh.", enums: {ParamEnum("Use clip", "0"), ParamEnum("Moving and settled", "1"), ParamEnum("Moving only", "2"), ParamEnum("Settled only", "3"), ParamEnum("Off", "4")})]
	int m_iCollision;

	[Attribute("", UIWidgets.Object, "Driver and passengers on a vehicle replica.")]
	ref array<ref RST_SeatInterval> m_aCrew;

	[Attribute("", UIWidgets.Object, "Ordered keyframes for this object.")]
	ref array<ref RST_Keyframe> m_aKeys;
}

[BaseContainerProps(), BaseContainerCustomStringTitleField("m_sName")]
class RST_SequenceCue
{
	[Attribute("0", UIWidgets.EditBox, "Time in milliseconds. Equal times fire in list order.")]
	int m_iTime;

	[Attribute("", UIWidgets.EditBox, "Cue passed to the local listener even when effects are disabled.")]
	string m_sName;

	[Attribute("", UIWidgets.EditBox, "Optional track label. Leave empty for the clip origin.")]
	string m_sTarget;

	[Attribute("0 0 0", UIWidgets.Coords, "Offset in clip axes from the origin or sampled track position.")]
	vector m_vOffset;

	[Attribute("", UIWidgets.ResourceNamePicker, "Optional particle effect.", "ptc")]
	ResourceName m_sParticle;

	[Attribute("1", UIWidgets.EditBox, "Particle size and velocity multiplier.", "0.01 10")]
	float m_fSize;

	[Attribute("", UIWidgets.ResourceNamePicker, "Optional sound project.", "acp")]
	ResourceName m_sSound;

	[Attribute("", UIWidgets.EditBox, "Exact event name from the sound project.")]
	string m_sEvent;

	[Attribute("8000", UIWidgets.EditBox, "Maximum effect lifetime in clip milliseconds.", "1 60000")]
	int m_iLifetime;
}

[BaseContainerProps(configRoot: true)]
class RST_TimelineClip
{
	[Attribute("1", UIWidgets.ComboBox, "Default for spawned meshes.", enums: {ParamEnum("Moving and settled", "1"), ParamEnum("Moving only", "2"), ParamEnum("Settled only", "3"), ParamEnum("Off", "4")})]
	int m_iCollision;

	[Attribute("", UIWidgets.Object, "Up to 32 objects and 512 keys total.")]
	ref array<ref RST_ObjectTrack> m_aTracks;

	[Attribute("", UIWidgets.Object, "Up to 64 sounds, particles or named cues in time order.")]
	ref array<ref RST_SequenceCue> m_aCues;

	//------------------------------------------------------------------------------------------------
	static RST_TimelineClip LoadClip(ResourceName path)
	{
		if (path.IsEmpty() || !path.GetPath().EndsWith(".conf"))
			return null;

		Resource data = BaseContainerTools.LoadContainer(path);
		if (!data || !data.IsValid() || !data.GetResource())
			return null;

		BaseContainer container = data.GetResource().ToBaseContainer();
		if (!container || container.GetClassName() != "RST_TimelineClip")
			return null;

		return RST_TimelineClip.Cast(BaseContainerTools.CreateInstanceFromContainer(container));
	}
}

//! One instance per start. Never mutate the clip resource or share entity handles across anchors.
class RST_ConfiguredPlayer : RST_TimelinePlayer
{
	//------------------------------------------------------------------------------------------------
	bool Configure(RST_TimelineClip clip, int collision = 0, float speed = 1, float yaw = 0, bool particles = true, bool sound = true)
	{
		m_sProblem = "clip or settings";
		if (!clip || m_iDuration || !m_aTracks.IsEmpty() || !m_aTimes.IsEmpty() || speed < 0.1 || speed > 4)
			return false;
		if (collision < 0 || collision > 4 || clip.m_iCollision < 1 || clip.m_iCollision > 4)
			return false;
		if ((clip.m_aTracks && clip.m_aTracks.Count() > 32) || (clip.m_aCues && clip.m_aCues.Count() > 64))
			return false;

		vector axes[3];
		Math3D.AnglesToMatrix(Vector(yaw, 0, 0), axes);
		map<string, RST_TimelineTrack> targets = new map<string, RST_TimelineTrack>();
		array<string> eases = {"linear", "smooth", "in", "out", "hold"};
		int count, intervals;
		if (clip.m_aTracks)
		{
			foreach (RST_ObjectTrack source : clip.m_aTracks)
			{
				m_sProblem = "track " + m_aTracks.Count();
				if (!source || source.m_sTarget.IsEmpty() || targets.Contains(source.m_sTarget) || !source.m_aKeys || source.m_aKeys.IsEmpty())
					return false;

				m_sProblem = source.m_sTarget;
				if (source.m_iCollision < 0 || source.m_iCollision > 4)
					return false;

				RST_TimelineTrack track = new RST_TimelineTrack();
				track.m_sTarget = source.m_sTarget;
				track.m_sMesh = source.m_sMesh;
				if (!source.m_sVehicle.IsEmpty() || !track.m_sMesh.IsEmpty())
				{
					if (!source.m_sVehicle.IsEmpty())
					{
						if (!track.m_sMesh.IsEmpty() || !source.m_sVehicle.GetPath().EndsWith(".et") || source.m_iEngine < 0 || source.m_iEngine > 2)
							return false;
						track.m_Vehicle = new RST_TimelineVehicle();
						track.m_Vehicle.m_sPrefab = source.m_sVehicle;
						track.m_Vehicle.m_iEngine = source.m_iEngine;
						track.m_bImpactAudio = sound;
						track.m_fSourceSpeed = speed;
					}
					else if (!track.m_sMesh.GetPath().EndsWith(".xob"))
						return false;
					int mode = collision;
					if (!mode)
						mode = source.m_iCollision;
					if (!mode)
						mode = clip.m_iCollision;
					track.m_bSolidDuring = mode == 1 || mode == 2;
					track.m_bSolidAtEnd = mode == 1 || mode == 3;
				}
				else if (source.m_iCollision > 0 && source.m_iCollision != 4)
					return false;

				int previous = -1;
				foreach (RST_Keyframe frame : source.m_aKeys)
				{
					count++;
					if (!frame || count > 512 || frame.m_iTime < 0 || frame.m_iTime > 3600000 || frame.m_iEase < 0 || frame.m_iEase >= eases.Count()
						|| frame.m_fScale < 0.001 || frame.m_fScale > 1000)
						return false;
					RST_TimelineKey key = new RST_TimelineKey();
					key.m_iTime = Math.Round(frame.m_iTime / speed);
					if (key.m_iTime <= previous)
						return false;
					previous = key.m_iTime;
					key.m_vPosition = frame.m_vPosition.Multiply3(axes);
					key.m_vRotation = frame.m_vRotation + Vector(yaw, 0, 0);
					key.m_fScale = frame.m_fScale;
					key.m_sEase = eases[frame.m_iEase];
					if (track.m_Vehicle && Math.AbsFloat(frame.m_fScale - 1) > 0.001)
						return false;
					if (frame.m_aDrive && !frame.m_aDrive.IsEmpty())
					{
						if (!track.m_Vehicle || !RST_TimelineTrack.ValidChannels(frame.m_aDrive))
							return false;
						key.m_aDrive = frame.m_aDrive;
					}
					track.m_aKeys.Insert(key);
				}
				if (source.m_aCrew)
				{
					int lastFrame = source.m_aKeys[source.m_aKeys.Count() - 1].m_iTime;
					foreach (RST_SeatInterval entry : source.m_aCrew)
					{
						intervals++;
						if (!track.m_Vehicle || intervals > 128 || !entry || entry.m_sSeat.IsEmpty() || entry.m_iIndex < 0 || entry.m_iIndex > 255
							|| !entry.m_sCharacter.GetPath().EndsWith(".et") || entry.m_iFrom < 0 || entry.m_iFrom > lastFrame
							|| (entry.m_iUntil != -1 && (entry.m_iUntil <= entry.m_iFrom || entry.m_iUntil > lastFrame)))
							return false;

						RST_TimelineRider rider = new RST_TimelineRider();
						rider.m_sSeat = entry.m_sSeat;
						rider.m_iIndex = entry.m_iIndex;
						rider.m_sCharacter = entry.m_sCharacter;
						rider.m_iFrom = Math.Round(entry.m_iFrom / speed);
						if (entry.m_iUntil >= 0)
						{
							rider.m_iUntil = Math.Round(entry.m_iUntil / speed);
							if (rider.m_iUntil <= rider.m_iFrom)
								return false;
						}
						foreach (RST_TimelineRider prior : track.m_Vehicle.m_aCrew)
						{
							if (prior.m_sSeat == rider.m_sSeat && prior.m_iIndex == rider.m_iIndex
								&& (prior.m_iUntil < 0 || rider.m_iFrom < prior.m_iUntil)
								&& (rider.m_iUntil < 0 || prior.m_iFrom < rider.m_iUntil))
								return false;
						}
						track.m_Vehicle.m_aCrew.Insert(rider);
					}
				}
				m_iDuration = Math.Max(m_iDuration, previous);
				m_aTracks.Insert(track);
				targets.Set(track.m_sTarget, track);
			}
		}

		int last;
		if (clip.m_aCues)
		{
			foreach (RST_SequenceCue cue : clip.m_aCues)
			{
				m_sProblem = "cue " + m_aTimes.Count();
				if (!cue || cue.m_sName.IsEmpty() || cue.m_iTime < last || cue.m_iTime > 3600000 || cue.m_iLifetime < 1 || cue.m_iLifetime > 60000)
					return false;

				m_sProblem = cue.m_sName;
				if ((!cue.m_sTarget.IsEmpty() && !targets.Contains(cue.m_sTarget)) || cue.m_sSound.IsEmpty() != cue.m_sEvent.IsEmpty()
					|| (!cue.m_sSound.IsEmpty() && !cue.m_sSound.GetPath().EndsWith(".acp"))
					|| (!cue.m_sParticle.IsEmpty() && !cue.m_sParticle.GetPath().EndsWith(".ptc")) || cue.m_fSize < 0.01 || cue.m_fSize > 10)
					return false;

				last = cue.m_iTime;
				int ms = Math.Round(last / speed);
				RST_TimelineEffect fx;
				if ((particles && !cue.m_sParticle.IsEmpty()) || (sound && !cue.m_sSound.IsEmpty()))
				{
					fx = new RST_TimelineEffect();
					fx.m_Target = targets.Get(cue.m_sTarget);
					fx.m_vOffset = cue.m_vOffset.Multiply3(axes);
					fx.m_iLifetime = Math.Max(1, Math.Round(cue.m_iLifetime / speed));
					fx.m_fSize = cue.m_fSize;
					if (particles)
						fx.m_sParticle = cue.m_sParticle;
					if (sound)
					{
						fx.m_sSound = cue.m_sSound;
						fx.m_sEvent = cue.m_sEvent;
					}
				}
				m_aTimes.Insert(ms);
				m_aNames.Insert(cue.m_sName);
				m_aEffects.Insert(fx);
				m_iDuration = Math.Max(m_iDuration, ms);
			}
		}

		m_sProblem = "zero duration";
		if (m_iDuration <= 0)
			return false;
		m_sProblem = "";
		return true;
	}
}
