// Local visual timeline. Keep a strong reference from the owning mission.
// The preview adapter and exported clip use the same implementation.
class RST_AnimKey
{
	int m_iTime;
	vector m_vPosition;
	vector m_vRotation;
	float m_fScale;
	string m_sEase;
	ref array<int> m_aDrive;
}

//! A seat interval on a local cinematic replica. Never adopt a real occupant.
class RST_AnimRider
{
	string m_sSeat;
	int m_iIndex;
	int m_iFrom;
	int m_iUntil = -1;
	ResourceName m_sCharacter;
	IEntity m_Actor;
	BaseCompartmentSlot m_Seat;

	//------------------------------------------------------------------------------------------------
	bool Active(int ms)
	{
		return ms >= m_iFrom && (m_iUntil < 0 || ms < m_iUntil);
	}

	//------------------------------------------------------------------------------------------------
	void Release()
	{
		if (m_Actor)
			SCR_EntityHelper.DeleteEntityAndChildren(m_Actor);
		m_Actor = null;
		m_Seat = null;
	}

	//------------------------------------------------------------------------------------------------
	bool Enter(IEntity replica, BaseCompartmentManagerComponent manager)
	{
		if (!manager || !replica)
			return false;

		array<BaseCompartmentSlot> seats = {};
		manager.GetCompartments(seats);
		int index;
		foreach (BaseCompartmentSlot seat : seats)
		{
			if (!seat || seat.GetCompartmentName() != m_sSeat)
				continue;
			if (index == m_iIndex)
			{
				m_Seat = seat;
				break;
			}
			index++;
		}
		if (!m_Seat || m_Seat.GetOccupant())
			return false;

		Resource asset = Resource.Load(m_sCharacter);
		if (!asset || !asset.IsValid() || !asset.GetResource())
			return false;

		IEntitySource src = asset.GetResource().ToEntitySource();
		if (!src || !src.GetClassName().ToType().IsInherited(ChimeraCharacter))
			return false;

		EntitySpawnParams params = new EntitySpawnParams();
		params.TransformMode = ETransformMode.WORLD;
		replica.GetWorldTransform(params.Transform);
		params.Transform[3] = m_Seat.GetPosition();
		m_Actor = GetGame().SpawnEntityPrefabLocal(asset, replica.GetWorld(), params);
		if (!m_Actor)
			return false;

		AIControlComponent ai = AIControlComponent.Cast(m_Actor.FindComponent(AIControlComponent));
		if (ai && ai.IsAIActivated())
			ai.DeactivateAI();

		CompartmentAccessComponent access = CompartmentAccessComponent.Cast(m_Actor.FindComponent(CompartmentAccessComponent));
		if (!access)
		{
			Release();
			return false;
		}

		m_Seat.SetCompartmentAccessible(true);
		bool accepted = access.GetInVehicle(m_Seat.GetOwner(), m_Seat, true, -1, ECloseDoorAfterActions.INVALID, true);
		m_Seat.SetCompartmentAccessible(false);
		if (!accepted)
			Release();
		return accepted;
	}
}

//! A local cinematic vehicle. Owns only its spawned prefab, never a live player's vehicle.
class RST_AnimVehicle
{
	ResourceName m_sPrefab;
	int m_iEngine;
	BaseVehicleControllerComponent m_Controller;
	VehicleWheeledSimulation m_Car;
	VehicleHelicopterSimulation m_Heli;
	protected ref array<int> m_aLayers = {};
	protected bool m_bRunning;
	protected bool m_bSolid;
	ref array<ref RST_AnimRider> m_aCrew = {};
	protected int m_iNextChange;
	protected int m_iCrewTime = -1;

	//------------------------------------------------------------------------------------------------
	void ClearCrew()
	{
		foreach (RST_AnimRider rider : m_aCrew)
			rider.Release();

		m_iCrewTime = -1;
		m_iNextChange = 0;
	}

	//------------------------------------------------------------------------------------------------
	bool SeatCrew(IEntity replica, int ms)
	{
		if (System.IsConsoleApp() || m_aCrew.IsEmpty())
			return true;
		if (ms >= m_iCrewTime && ms < m_iNextChange)
			return true;

		BaseCompartmentManagerComponent manager = BaseCompartmentManagerComponent.Cast(replica.FindComponent(BaseCompartmentManagerComponent));
		m_iCrewTime = ms;
		m_iNextChange = int.MAX;
		// Vacate all expired seats before processing a swap or backward seek.
		foreach (RST_AnimRider previous : m_aCrew)
		{
			if (!previous.Active(ms))
				previous.Release();
		}

		foreach (RST_AnimRider rider : m_aCrew)
		{
			if (rider.m_iFrom > ms)
				m_iNextChange = Math.Min(m_iNextChange, rider.m_iFrom);
			if (rider.m_iUntil > ms)
				m_iNextChange = Math.Min(m_iNextChange, rider.m_iUntil);
			if (rider.Active(ms) && !rider.m_Actor && !rider.Enter(replica, manager))
			{
				PrintFormat("Timeline seat %1/%2 failed for %3", rider.m_sSeat, rider.m_iIndex, rider.m_sCharacter, level: LogLevel.ERROR);
				ClearCrew();
				return false;
			}
		}
		return true;
	}


	//------------------------------------------------------------------------------------------------
	IEntity Spawn(BaseWorld world, vector pose[4])
	{
		Resource asset = Resource.Load(m_sPrefab);
		if (!asset || !asset.IsValid() || !asset.GetResource())
			return null;

		IEntitySource src = asset.GetResource().ToEntitySource();
		if (!src || !src.GetClassName().ToType().IsInherited(Vehicle))
			return null;

		EntitySpawnParams params = new EntitySpawnParams();
		params.TransformMode = ETransformMode.WORLD;
		Math3D.MatrixCopy(pose, params.Transform);
		IEntity entity = GetGame().SpawnEntityPrefabLocal(asset, world, params);
		if (!entity)
			return null;

		m_Controller = BaseVehicleControllerComponent.Cast(entity.FindComponent(BaseVehicleControllerComponent));
		m_Car = VehicleWheeledSimulation.Cast(entity.FindComponent(VehicleWheeledSimulation));
		m_Heli = VehicleHelicopterSimulation.Cast(entity.FindComponent(VehicleHelicopterSimulation));
		Physics body = entity.GetPhysics();
		if (!body || !m_Controller || (!m_Car && !m_Heli))
		{
			SCR_EntityHelper.DeleteEntityAndChildren(entity);
			return null;
		}

		SCR_BaseCompartmentManagerComponent manager = SCR_BaseCompartmentManagerComponent.Cast(entity.FindComponent(SCR_BaseCompartmentManagerComponent));
		if (manager)
		{
			array<BaseCompartmentSlot> seats = {};
			manager.GetCompartments(seats);
			foreach (BaseCompartmentSlot seat : seats)
			{
				if (seat)
					seat.SetCompartmentAccessible(false);
			}
			manager.SetCompartmentsAccessibleForAI(false);
		}

		m_aLayers.Clear();
		for (int i = 0; i < body.GetNumGeoms(); i++)
			m_aLayers.Insert(body.GetGeomInteractionLayer(i));
		m_bSolid = true;
		m_bRunning = false;
		Freeze(entity, false);
		return entity;
	}

	//------------------------------------------------------------------------------------------------
	protected void Collision(Physics body, bool solid)
	{
		if (solid == m_bSolid)
			return;

		int count = Math.Min(body.GetNumGeoms(), m_aLayers.Count());
		for (int i = 0; i < count; i++)
		{
			int layer;
			if (solid)
				layer = m_aLayers[i];
			body.SetGeomInteractionLayer(i, layer);
		}
		m_bSolid = solid;
	}

	//------------------------------------------------------------------------------------------------
	void Freeze(IEntity entity, bool solid)
	{
		if (m_Controller && m_Controller.IsEngineOn())
			m_Controller.ForceStopEngine();
		Physics body = entity.GetPhysics();
		if (body)
		{
			body.ChangeSimulationState(SimulationState.COLLISION);
			Collision(body, solid);
		}
		m_bRunning = false;
	}

	//------------------------------------------------------------------------------------------------
	bool Drive(IEntity entity, vector pose[4], vector next[4], RST_AnimKey a, RST_AnimKey b, float t, bool solid)
	{
		Physics body = entity.GetPhysics();
		if (!body || !m_Controller || (!m_Car && !m_Heli))
			return false;

		Collision(body, solid);
		if (!m_bRunning)
		{
			entity.SetTransform(pose);
			entity.Update();
			body.ChangeSimulationState(SimulationState.SIMULATION);
			if (m_Car)
				m_Car.ForceEnableSimulation();
			m_bRunning = true;
		}

		bool engine = m_iEngine != 2;
		// A mesh-only legacy take has no inputs. Estimate controls over the same look-ahead as the body.
		float speed = vector.Distance(pose[3], next[3]) / 0.04;
		float throttle = Math.Clamp(speed / 24.0, 0.05, 0.85);
		float steering;
		float brake;
		float clutch = 1;
		bool hand;
		int gear = Math.Clamp(2 + Math.Floor(speed / 7), 2, 5);
		if (a.m_aDrive && b.m_aDrive)
		{
			if (m_iEngine == 0)
				engine = a.m_aDrive[0] == 1;
			throttle = Math.Lerp(a.m_aDrive[2], b.m_aDrive[2], t) * 0.01;
			steering = Math.Lerp(a.m_aDrive[3], b.m_aDrive[3], t) * 0.01;
			brake = Math.Lerp(a.m_aDrive[4], b.m_aDrive[4], t) * 0.01;
			gear = a.m_aDrive[5];
			clutch = Math.Lerp(a.m_aDrive[6], b.m_aDrive[6], t) * 0.01;
			hand = a.m_aDrive[7] == 1;
		}
		else if (m_Heli)
			throttle = 1;
		else if (speed > 0.5)
			steering = Math.Clamp(vector.Dot(next[2], pose[0]) * 100 / speed, -1, 1);
		else
		{
			clutch = 0;
			gear = 1;
		}

		if (engine && !m_Controller.IsEngineOn())
		{
			ForceStartEngineParams startup = new ForceStartEngineParams();
			if (m_Heli)
			{
				// GetAltitudeAGL can still be zero on spawn or refer to the old pose after a seek.
				vector point = pose[3];
				float height = point[1] - entity.GetWorld().GetSurfaceY(point[0], point[2]);
				startup.m_bAirborne = height > 2;
				if (a.m_aDrive && b.m_aDrive && m_Heli.RotorCount() > 0)
				{
					// Respect a recorded cold start, even on a raised pad. A running take can begin on the ground.
					float recorded = Math.Lerp(a.m_aDrive[1], b.m_aDrive[1], t);
					float target = Math.AbsFloat(m_Heli.RotorGetRPMTarget(0));
					startup.m_bAirborne = recorded > 0 && (height > 2 || (target > 0 && recorded >= target * 0.9));
				}
			}
			m_Controller.ForceStartEngine(startup);
		}
		else if (!engine && m_Controller.IsEngineOn())
			m_Controller.ForceStopEngine();

		if (m_Car)
		{
			CarControllerComponent driver = CarControllerComponent.Cast(m_Controller);
			if (driver)
				driver.SetPersistentHandBrake(hand);
			m_Car.SetBreak(brake, hand);
			gear = Math.Clamp(gear, 0, m_Car.GearboxGearsCount() - 1);
			if (m_Car.GetGear() != gear)
				m_Car.SetGear(gear);
			m_Car.SetClutch(clutch);
			m_Car.SetThrottle(throttle);
			m_Car.SetSteering(steering);
		}
		else
			m_Heli.SetThrottle(throttle);

		body.SetActive(ActiveState.ACTIVE);
		// SetTargetMatrix preserves the engine's substep interpolation between script frames.
		body.SetTargetMatrix(next, 0.04);
		return true;
	}
}

class RST_AnimTrack
{
	string m_sTarget;
	ResourceName m_sMesh;
	ref RST_AnimVehicle m_Vehicle;
	ref array<ref RST_AnimKey> m_aKeys = {};
	IEntity m_Entity;
	vector m_aOriginal[4];
	int m_iSegment;
	bool m_bSolidAtEnd;
	bool m_bSolidDuring;
	bool m_bSettled;
	bool m_bMovingBody;
	bool m_bImpactAudio = true;
	float m_fSourceSpeed = 1;
	int m_iImpactStarts, m_iImpactFailures;
	AudioHandle m_LastImpactSound = AudioHandle.Invalid;
	protected int m_iNextImpact, m_iLastImpact = -10000;

	//------------------------------------------------------------------------------------------------
	static bool ValidChannels(array<int> drive)
	{
		int n = drive.Count();
		if (n == 8)
			return true;
		if (n == 9)
			return drive[8] == 0;
		return n == 14 && drive[8] >= 1 && drive[8] <= 4 && drive[10] > 0 && drive[10] <= 100000000
			&& Math.AbsFloat(drive[11]) <= 100000 && Math.AbsFloat(drive[12]) <= 100000 && Math.AbsFloat(drive[13]) <= 100000;
	}

	//------------------------------------------------------------------------------------------------
	//! Same signals and local event as SCR_ImpactEffectComponent. No collision, damage or RPC.
	protected void Impact(int eventIndex, int surface, float momentum, vector offset)
	{
		SoundComponent sound = SoundComponent.Cast(m_Entity.FindComponent(SoundComponent));
		SignalsManagerComponent signals = SignalsManagerComponent.Cast(m_Entity.FindComponent(SignalsManagerComponent));
		if (!sound || !signals)
		{
			m_iImpactFailures++;
			return;
		}
		signals.SetSignalValue(signals.AddOrFindSignal("ImpactSurface"), surface);
		signals.SetSignalValue(signals.AddOrFindSignal("CollisionDM"), momentum);
		string eventName = typename.EnumToString(SCR_EImpactSoundEvent, eventIndex);
		vector transform[4];
		m_Entity.GetWorldTransform(transform);
		transform[3] = m_Entity.CoordToParent(offset);
		AudioHandle handle = sound.SoundEventTransform(eventName, transform);
		if (handle != AudioHandle.Invalid)
		{
			m_LastImpactSound = handle;
			m_iImpactStarts++;
		}
		else
			m_iImpactFailures++;
	}

	//------------------------------------------------------------------------------------------------
	//! Estimate hard stops when telemetry lacks a sound event, including skid landings.
	protected void EstimateImpact(int index)
	{
		RST_AnimKey key = m_aKeys[index];
		int ms = key.m_iTime;
		if (m_fSourceSpeed <= 0)
			return;
		int window = Math.Max(1, Math.Round(80.0 / m_fSourceSpeed));
		if (ms < 2 * window || ms + 2 * window > m_aKeys[m_aKeys.Count() - 1].m_iTime || ms - m_iLastImpact < 5 * window)
			return;
		int before = index;
		int after = index;
		while (before > 0 && ms - m_aKeys[before].m_iTime < window)
			before--;
		while (after + 1 < m_aKeys.Count() && m_aKeys[after].m_iTime - ms < window)
			after++;
		int dt1 = ms - m_aKeys[before].m_iTime;
		int dt2 = m_aKeys[after].m_iTime - ms;
		if (dt1 <= 0 || dt2 <= 0 || dt1 > window * 2 || dt2 > window * 2)
			return;
		vector incoming = (key.m_vPosition - m_aKeys[before].m_vPosition) * (1000.0 / (dt1 * m_fSourceSpeed));
		vector outgoing = (m_aKeys[after].m_vPosition - key.m_vPosition) * (1000.0 / (dt2 * m_fSourceSpeed));
		if (incoming.Length() > 140 || incoming.Length() - outgoing.Length() < 4.5)
			return;
		// A game-reported contact takes precedence even if the impulse spans several keys.
		for (int ahead = index + 1; ahead < m_aKeys.Count() && m_aKeys[ahead].m_iTime - ms <= window * 3; ahead++)
		{
			if (m_aKeys[ahead].m_aDrive && m_aKeys[ahead].m_aDrive.Count() == 14)
				return;
		}
		int left = before;
		int right = after;
		RST_AnimKey start = m_aKeys[before];
		RST_AnimKey end = m_aKeys[after];
		while (left > 0 && start.m_iTime - m_aKeys[left].m_iTime < window)
			left--;
		while (right + 1 < m_aKeys.Count() && m_aKeys[right].m_iTime - end.m_iTime < window)
			right++;
		int dtBefore = start.m_iTime - m_aKeys[left].m_iTime;
		int dtAfter = m_aKeys[right].m_iTime - end.m_iTime;
		if (dtBefore <= 0 || dtAfter <= 0 || dtBefore > 2 * window || dtAfter > 2 * window)
			return;
		vector prior = (start.m_vPosition - m_aKeys[left].m_vPosition) * (1000.0 / (dtBefore * m_fSourceSpeed));
		vector later = (m_aKeys[right].m_vPosition - end.m_vPosition) * (1000.0 / (dtAfter * m_fSourceSpeed));
		if (vector.Distance(prior, incoming) > 3 || vector.Distance(later, outgoing) > 3)
			return;
		SCR_ImpactEffectComponent effect = SCR_ImpactEffectComponent.Cast(m_Entity.FindComponent(SCR_ImpactEffectComponent));
		if (!effect || !m_Entity.GetPhysics())
			return;
		vector delta = outgoing - incoming;
		Impact(effect.GetImpactSoundEventIndex(delta.Normalized()), 0, delta.Length() * m_Entity.GetPhysics().GetMass(), vector.Zero);
		m_iLastImpact = ms;
	}

	//------------------------------------------------------------------------------------------------
	protected void AdvanceImpacts(bool live)
	{
		if (!m_bImpactAudio || System.IsConsoleApp())
			return;
		if (!live)
		{
			if (m_LastImpactSound != AudioHandle.Invalid && AudioSystem.IsSoundPlayed(m_LastImpactSound))
				AudioSystem.TerminateSound(m_LastImpactSound);
			m_LastImpactSound = AudioHandle.Invalid;
			m_iNextImpact = m_iSegment + 1;
			m_iLastImpact = -10000;
			return;
		}
		while (m_iNextImpact <= m_iSegment)
		{
			int index = m_iNextImpact++;
			array<int> channels = m_aKeys[index].m_aDrive;
			if (!channels)
				continue;
			if (channels.Count() == 14)
			{
				m_iLastImpact = m_aKeys[index].m_iTime;
				Impact(channels[8] - 1, channels[9], channels[10], Vector(channels[11], channels[12], channels[13]) * 0.001);
			}
			else
				EstimateImpact(index);
		}
	}

	//------------------------------------------------------------------------------------------------
	bool Bind(BaseWorld world, vector origin = "0 0 0")
	{
		if (m_Vehicle)
		{
			m_iNextImpact = 0;
			m_iLastImpact = -10000;
			m_iImpactStarts = 0;
			m_iImpactFailures = 0;
			m_LastImpactSound = AudioHandle.Invalid;
			vector start[4];
			Sample(0, origin, start);
			m_Entity = m_Vehicle.Spawn(world, start);
			return m_Entity && m_Vehicle.SeatCrew(m_Entity, 0);
		}

		if (m_sMesh.IsEmpty())
		{
			IEntity target = world.FindEntityByName(m_sTarget);
			if (!target || target.GetName() != m_sTarget || target.GetParent() || target.GetPhysics() ||
				target.FindComponent(RplComponent) || target.IsInherited(CinematicEntity))
				return false;

			m_Entity = target;
			m_Entity.GetTransform(m_aOriginal);
			return true;
		}

		Resource mesh = Resource.Load(m_sMesh);
		if (!mesh || !mesh.IsValid() || !mesh.GetResource() || !mesh.GetResource().ToVObject())
			return false;

		m_Entity = GetGame().SpawnEntity(GenericEntity, world);
		if (!m_Entity)
			return false;

		m_Entity.SetObject(mesh.GetResource().ToVObject(), "");
		m_Entity.SetFlags(EntityFlags.VISIBLE);
		return true;
	}

	//------------------------------------------------------------------------------------------------
	void Release()
	{
		m_bSettled = false;
		m_bMovingBody = false;
		if (m_Vehicle)
			m_Vehicle.ClearCrew();
		if (!m_Entity)
			return;

		if (m_Vehicle)
		{
			m_Vehicle.Freeze(m_Entity, false);
			SCR_EntityHelper.DeleteEntityAndChildren(m_Entity);
		}
		else if (m_sMesh.IsEmpty())
		{
			m_Entity.SetTransform(m_aOriginal);
			m_Entity.Update();
		}
		else
		{
			delete m_Entity;
		}

		m_Entity = null;
	}

	//------------------------------------------------------------------------------------------------
	void Sample(int timeMs, vector origin, out vector pose[4])
	{
		while (m_iSegment > 0 && timeMs < m_aKeys[m_iSegment].m_iTime)
			m_iSegment--;

		while (m_iSegment + 1 < m_aKeys.Count() && timeMs >= m_aKeys[m_iSegment + 1].m_iTime)
			m_iSegment++;

		RST_AnimKey a = m_aKeys[m_iSegment];
		RST_AnimKey b = a;
		float t;
		if (m_iSegment + 1 < m_aKeys.Count() && timeMs > a.m_iTime)
		{
			b = m_aKeys[m_iSegment + 1];
			t = 1.0 * (timeMs - a.m_iTime) / (b.m_iTime - a.m_iTime);
			switch (a.m_sEase)
			{
				case "hold":
					t = 0;
					break;
				case "in":
					t = t * t;
					break;
				case "out":
					t = t * (2 - t);
					break;
				case "smooth":
					t = t * t * (3 - 2 * t);
					break;
			}
		}

		// Unwrapped YPR allows deliberate multi-turn rolls.
		Math3D.AnglesToMatrix(vector.Lerp(a.m_vRotation, b.m_vRotation, t), pose);
		float scale = Math.Lerp(a.m_fScale, b.m_fScale, t);
		for (int axis = 0; axis < 3; axis++)
			pose[axis] = pose[axis] * scale;

		pose[3] = origin + vector.Lerp(a.m_vPosition, b.m_vPosition, t);
	}

	//------------------------------------------------------------------------------------------------
	bool Apply(int timeMs, vector origin, bool atEnd, bool live = false)
	{
		if (m_Vehicle)
		{
			if (!m_Vehicle.SeatCrew(m_Entity, timeMs))
				return false;

			vector frame[4];
			Sample(timeMs, origin, frame);
			AdvanceImpacts(live);
			m_bMovingBody = !atEnd && m_bSolidDuring;
			m_bSettled = atEnd && m_bSolidAtEnd;
			if (!live || atEnd)
			{
				m_Vehicle.Freeze(m_Entity, m_bSettled || m_bMovingBody);
				m_Entity.SetTransform(frame);
				m_Entity.Update();
				return true;
			}

			RST_AnimKey a = m_aKeys[m_iSegment];
			RST_AnimKey b = a;
			float t;
			if (m_iSegment + 1 < m_aKeys.Count() && timeMs >= a.m_iTime)
			{
				b = m_aKeys[m_iSegment + 1];
				float dt = b.m_iTime - a.m_iTime;
				t = (timeMs - a.m_iTime) / dt;
			}

			vector next[4];
			int currentSegment = m_iSegment;
			Sample(timeMs + 40, origin, next);
			m_iSegment = currentSegment;
			return m_Vehicle.Drive(m_Entity, frame, next, a, b, t, m_bMovingBody);
		}

		if (atEnd && m_bSettled)
			return m_Entity.GetPhysics() != null;

		// Remove the old shape before changing phases or rewinding a settled track.
		if (m_bSettled || (atEnd && m_bMovingBody))
		{
			Physics oldBody = m_Entity.GetPhysics();
			if (oldBody)
				oldBody.Destroy();

			m_bSettled = false;
			m_bMovingBody = false;
		}

		vector pose[4];
		Sample(timeMs, origin, pose);
		m_Entity.SetTransform(pose);
		m_Entity.Update();

		if (m_bMovingBody)
			return m_Entity.GetPhysics() != null;

		if ((atEnd && !m_bSolidAtEnd) || (!atEnd && !m_bSolidDuring))
			return true;

		if (m_sMesh.IsEmpty() || m_Entity.GetPhysics())
			return false;

		Physics body;
		if (atEnd)
			body = Physics.CreateStatic(m_Entity, -1);
		else
		{
			// Keep one movable body in the collision world. Only the authored keys drive it.
			body = Physics.CreateDynamic(m_Entity, 1, -1);
			if (body)
				body.ChangeSimulationState(SimulationState.COLLISION);
		}

		if (!body || body.GetNumGeoms() < 1 || body.GetSimulationState() != SimulationState.COLLISION)
			return false;

		m_bSettled = atEnd;
		m_bMovingBody = !atEnd;
		return true;
	}
}

//! A cue owns only its own emitter and audio handle. Position is sampled once.
class RST_AnimEffect
{
	vector m_vOffset;
	ResourceName m_sParticle;
	float m_fSize;
	ResourceName m_sSound;
	string m_sEvent;
	int m_iLifetime;
	RST_AnimTrack m_Target;
	ParticleEffectEntity m_Emitter;
	AudioHandle m_Audio = AudioHandle.Invalid;

	//------------------------------------------------------------------------------------------------
	void Emit(vector origin, int cueMs)
	{
		vector pose[4];
		Math3D.MatrixIdentity4(pose);
		if (m_Target && m_Target.m_Entity)
		{
			vector sample[4];
			m_Target.Sample(cueMs, origin, sample);
			origin = sample[3];
		}

		pose[3] = origin + m_vOffset;
		if (!m_sParticle.IsEmpty())
		{
			ParticleEffectEntitySpawnParams params = new ParticleEffectEntitySpawnParams();
			params.TransformMode = ETransformMode.WORLD;
			params.Transform[3] = pose[3];
			m_Emitter = ParticleEffectEntity.SpawnParticleEffect(m_sParticle, params);
			if (m_Emitter && m_fSize != 1)
			{
				Particles particles = m_Emitter.GetParticles();
				if (particles)
				{
					particles.MultParam(-1, EmitterParam.SIZE, m_fSize);
					particles.MultParam(-1, EmitterParam.VELOCITY, m_fSize);
					particles.MultParam(-1, EmitterParam.VELOCITY_RND, m_fSize);
				}
			}
		}

		if (!m_sSound.IsEmpty())
			m_Audio = AudioSystem.PlayEvent(m_sSound, m_sEvent, pose);

		GetGame().GetCallqueue().CallLater(Clear, m_iLifetime);
	}

	//------------------------------------------------------------------------------------------------
	void Clear()
	{
		GetGame().GetCallqueue().Remove(Clear);
		if (m_Emitter)
			m_Emitter.Stop();

		m_Emitter = null;
		if (m_Audio != AudioHandle.Invalid)
			AudioSystem.TerminateSound(m_Audio);

		m_Audio = AudioHandle.Invalid;
	}
}

class RST_AnimPlayer
{
	ref array<ref RST_AnimTrack> m_aTracks = {};
	ref ScriptInvoker m_OnCue = new ScriptInvoker();
	BaseWorld m_World;
	string m_sState = "idle";
	string m_sProblem;
	int m_iTime;
	int m_iDuration;
	int m_iNextCue;
	string m_sLastCue;
	int m_iParticleStarts;
	int m_iSoundStarts;
	int m_iEffectFailures;
	ref array<ref RST_AnimEffect> m_aEffects = {};
	protected ref array<int> m_aTimes = {};
	protected ref array<string> m_aNames = {};
	protected vector m_vOrigin;
	protected float m_fStart;
	protected bool m_bInCue;

	//------------------------------------------------------------------------------------------------
	//! Internal compact records produced by the clip compiler.
	bool AddRecord(string record)
	{
		array<string> fields = {};
		record.Split("|", fields, false);
		if (fields.Count() == 6 && fields[0] == "S" && !m_aTracks.IsEmpty())
		{
			RST_AnimVehicle parent = m_aTracks[m_aTracks.Count() - 1].m_Vehicle;
			if (!parent || parent.m_aCrew.Count() >= 128 || !fields[5].EndsWith(".et"))
				return false;

			RST_AnimRider rider = new RST_AnimRider();
			rider.m_sSeat = fields[1];
			rider.m_iIndex = fields[2].ToInt();
			rider.m_iFrom = fields[3].ToInt();
			rider.m_iUntil = fields[4].ToInt();
			rider.m_sCharacter = fields[5];
			parent.m_aCrew.Insert(rider);
			return true;
		}

		if (fields.Count() == 5 && fields[0] == "V")
		{
			if (m_aTracks.Count() >= 32 || !fields[2].EndsWith(".et"))
				return false;

			RST_AnimTrack vehicle = new RST_AnimTrack();
			vehicle.m_sTarget = fields[1];
			vehicle.m_Vehicle = new RST_AnimVehicle();
			vehicle.m_Vehicle.m_sPrefab = fields[2];
			vehicle.m_Vehicle.m_iEngine = fields[3].ToInt();
			vehicle.m_bSolidDuring = fields[4] == "moving" || fields[4] == "both";
			vehicle.m_bSolidAtEnd = fields[4] == "settled" || fields[4] == "both";
			m_aTracks.Insert(vehicle);
			return true;
		}

		if ((fields.Count() == 3 || fields.Count() == 4) && fields[0] == "T")
		{
			if (m_aTracks.Count() >= 32)
				return false;

			RST_AnimTrack track = new RST_AnimTrack();
			track.m_sTarget = fields[1];
			if (fields[2] != "-")
				track.m_sMesh = fields[2];

			if (fields.Count() == 4)
			{
				if (track.m_sMesh.IsEmpty() || (fields[3] != "static" && fields[3] != "moving" && fields[3] != "both"))
					return false;

				track.m_bSolidAtEnd = fields[3] != "moving";
				track.m_bSolidDuring = fields[3] != "static";
			}

			m_aTracks.Insert(track);
			return true;
		}

		if ((fields.Count() == 5 || fields.Count() == 6) && fields[0] == "K" && !m_aTracks.IsEmpty())
		{
			RST_AnimKey key = new RST_AnimKey();
			key.m_iTime = fields[1].ToInt();
			array<string> values = {};
			fields[2].Split(",", values, false);
			if (values.Count() != 6)
				return false;

			key.m_vPosition = Vector(values[0].ToFloat(), values[1].ToFloat(), values[2].ToFloat());
			key.m_vRotation = Vector(values[3].ToFloat(), values[4].ToFloat(), values[5].ToFloat());
			key.m_fScale = fields[3].ToFloat();
			key.m_sEase = fields[4];
			if (fields.Count() == 6)
			{
				array<string> controls = {};
				fields[5].Split(",", controls, false);
				if (!m_aTracks[m_aTracks.Count() - 1].m_Vehicle)
					return false;
				key.m_aDrive = {};
				foreach (string value : controls)
					key.m_aDrive.Insert(value.ToInt());
				if (!RST_AnimTrack.ValidChannels(key.m_aDrive))
					return false;
			}
			array<ref RST_AnimKey> keys = m_aTracks[m_aTracks.Count() - 1].m_aKeys;
			if (key.m_iTime < 0 || (!keys.IsEmpty() && keys[keys.Count() - 1].m_iTime >= key.m_iTime))
				return false;

			keys.Insert(key);
			m_iDuration = Math.Max(m_iDuration, key.m_iTime);
			return true;
		}

		if ((fields.Count() == 3 || fields.Count() == 10) && fields[0] == "C")
		{
			RST_AnimEffect fx;
			if (fields.Count() == 10)
			{
				array<string> xyz = {};
				fields[3].Split(",", xyz, false);
				if (xyz.Count() != 3)
					return false;

				fx = new RST_AnimEffect();
				fx.m_vOffset = Vector(xyz[0].ToFloat(), xyz[1].ToFloat(), xyz[2].ToFloat());
				if (fields[4] != "-")
					fx.m_sParticle = fields[4];

				fx.m_fSize = fields[5].ToFloat();
				if (fields[6] != "-")
					fx.m_sSound = fields[6];

				fx.m_sEvent = fields[7];
				fx.m_iLifetime = fields[8].ToInt();
				if (fields[9] != "-")
				{
					foreach (RST_AnimTrack candidate : m_aTracks)
					{
						if (candidate.m_sTarget == fields[9])
							fx.m_Target = candidate;
					}

					if (!fx.m_Target)
						return false;
				}
			}

			m_aEffects.Insert(fx);
			int timeMs = fields[1].ToInt();
			m_aTimes.Insert(timeMs);
			m_aNames.Insert(fields[2]);
			m_iDuration = Math.Max(m_iDuration, timeMs);
			return true;
		}

		return false;
	}

	//------------------------------------------------------------------------------------------------
	bool Bind(vector origin)
	{
		m_sProblem = "";
		if (m_sState != "idle" || m_iDuration <= 0 || !GetGame() || !GetGame().GetWorld())
			return false;

		m_vOrigin = origin;
		m_World = GetGame().GetWorld();
		foreach (RST_AnimTrack track : m_aTracks)
		{
			if (track.m_aKeys.IsEmpty() || !track.Bind(m_World, origin))
			{
				m_sProblem = track.m_sTarget;
				Stop();
				return false;
			}
		}

		if (!System.IsConsoleApp())
		{
			array<ResourceName> loaded = {};
			foreach (RST_AnimEffect effect : m_aEffects)
			{
				if (effect && !effect.m_sSound.IsEmpty() && !loaded.Contains(effect.m_sSound))
				{
					AudioSystem.PlayEventInitialize(effect.m_sSound);
					loaded.Insert(effect.m_sSound);
				}
			}
		}

		m_sState = "paused";
		return true;
	}

	//------------------------------------------------------------------------------------------------
	protected bool Apply(int timeMs)
	{
		foreach (RST_AnimTrack track : m_aTracks)
		{
			if (!track.m_Entity || track.m_Entity.GetWorld() != m_World)
			{
				m_sProblem = track.m_sTarget;
				BaseWorld previousWorld = m_World;
				Stop();
				m_World = previousWorld;
				m_sState = "target_lost";
				return false;
			}
		}

		m_iTime = timeMs;
		foreach (RST_AnimTrack item : m_aTracks)
		{
			if (!item.Apply(m_iTime, m_vOrigin, timeMs == m_iDuration, m_sState == "playing"))
			{
				m_sProblem = item.m_sTarget;
				BaseWorld boundWorld = m_World;
				Stop();
				m_World = boundWorld;
				m_sState = "collision_failed";
				return false;
			}
		}

		return true;
	}

	//------------------------------------------------------------------------------------------------
	protected void ClearEffects()
	{
		foreach (RST_AnimEffect fx : m_aEffects)
		{
			if (fx)
				fx.Clear();
		}

		m_iParticleStarts = 0;
		m_iSoundStarts = 0;
		m_iEffectFailures = 0;
	}

	//------------------------------------------------------------------------------------------------
	protected void Emit(RST_AnimEffect fx)
	{
		if (!fx || System.IsConsoleApp())
			return;

		fx.Emit(m_vOrigin, m_aTimes[m_iNextCue]);
		if (!fx.m_sParticle.IsEmpty())
		{
			if (fx.m_Emitter)
				m_iParticleStarts++;
			else
				m_iEffectFailures++;
		}

		if (!fx.m_sSound.IsEmpty())
		{
			if (fx.m_Audio != AudioHandle.Invalid)
				m_iSoundStarts++;
			else
				m_iEffectFailures++;
		}
	}

	//------------------------------------------------------------------------------------------------
	protected void Tick()
	{
		if (!m_World || m_sState != "playing")
			return;

		int now = Math.Clamp(Math.Round(m_World.GetWorldTime() - m_fStart), m_iTime, m_iDuration);
		if (!Apply(now))
			return;

		while (m_iNextCue < m_aTimes.Count() && m_aTimes[m_iNextCue] <= now)
		{
			m_sLastCue = m_aNames[m_iNextCue];
			Emit(m_aEffects[m_iNextCue]);
			m_iNextCue++;
			m_bInCue = true;
			m_OnCue.Invoke(m_sLastCue, m_aTimes[m_iNextCue - 1]);
			m_bInCue = false;
			if (m_sState != "playing")
				return;
		}

		if (now >= m_iDuration)
		{
			GetGame().GetCallqueue().Remove(Tick);
			m_sState = "finished";
		}
	}

	//------------------------------------------------------------------------------------------------
	bool Resume()
	{
		if (m_bInCue || !m_World || m_sState != "paused")
			return false;

		m_fStart = m_World.GetWorldTime() - m_iTime;
		m_sState = "playing";
		GetGame().GetCallqueue().CallLater(Tick, 0, true);
		Tick();
		return m_sState == "playing" || m_sState == "finished";
	}

	//------------------------------------------------------------------------------------------------
	bool Pause()
	{
		if (m_bInCue || m_sState != "playing")
			return false;

		GetGame().GetCallqueue().Remove(Tick);
		m_sState = "paused";
		foreach (RST_AnimTrack track : m_aTracks)
		{
			if (track.m_Vehicle && track.m_Entity)
				track.Apply(m_iTime, m_vOrigin, m_iTime == m_iDuration);
		}
		return true;
	}

	//------------------------------------------------------------------------------------------------
	//! Seek is silent. Resume emits only cues strictly after the selected time.
	bool Seek(int timeMs)
	{
		if (m_bInCue || !m_World || timeMs < 0 || timeMs > m_iDuration)
			return false;

		if (m_sState != "playing" && m_sState != "paused" && m_sState != "finished")
			return false;

		Pause();
		ClearEffects();
		m_iNextCue = 0;
		m_sLastCue = "";
		while (m_iNextCue < m_aTimes.Count() && m_aTimes[m_iNextCue] <= timeMs)
			m_iNextCue++;

		m_sState = "paused";
		return Apply(timeMs);
	}

	//------------------------------------------------------------------------------------------------
	bool Play(vector origin = "0 0 0")
	{
		if (m_bInCue || m_sState != "idle" || !Bind(origin))
			return false;

		return Resume();
	}

	//------------------------------------------------------------------------------------------------
	bool Replay()
	{
		if (!Seek(0))
			return false;

		m_iNextCue = 0;
		return Resume();
	}

	//------------------------------------------------------------------------------------------------
	void Stop()
	{
		if (m_sState == "playing")
			GetGame().GetCallqueue().Remove(Tick);

		ClearEffects();
		foreach (RST_AnimTrack track : m_aTracks)
			track.Release();

		m_iTime = 0;
		m_iNextCue = 0;
		m_sLastCue = "";
		m_sState = "idle";
		m_World = null;
	}
}
