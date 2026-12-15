//! Listen only on the recorded instance, after the game has selected the audible contact.
modded class SCR_ImpactEffectComponent
{
	protected ref ScriptInvoker m_RST_Impact;

	//------------------------------------------------------------------------------------------------
	ScriptInvoker RST_OnImpactSound()
	{
		if (!m_RST_Impact)
			m_RST_Impact = new ScriptInvoker();
		return m_RST_Impact;
	}

	//------------------------------------------------------------------------------------------------
	override protected void PlayImpactSoundOffset(SCR_EImpactSoundEvent eventIndex, vector offset, int surface, float collisionDM)
	{
		super.PlayImpactSoundOffset(eventIndex, offset, surface, collisionDM);
		if (m_RST_Impact)
			m_RST_Impact.Invoke(eventIndex, offset, surface, collisionDM);
	}
}

//! Sparse seat history. Runtime references never enter the recording.
class RST_RecordedSeat
{
	string m_sSeat;
	int m_iIndex;
	int m_iFrom;
	int m_iUntil = -1;
	ResourceName m_sPrefab;
	IEntity m_Occupant;

	//------------------------------------------------------------------------------------------------
	string Encode()
	{
		return string.Format("S|%1|%2|%3|%4|%5", m_sSeat, m_iIndex, m_iFrom, m_iUntil, m_sPrefab);
	}
}

// Authoring only. Samples the world pose after simulation. Never takes control of a subject.
[ComponentEditorProps(category: "Mission/Timeline", description: "Record an entity or the local occupied vehicle to a profile file.")]
class RST_MotionRecorderComponentClass : ScriptComponentClass
{
}

class RST_MotionRecorderComponent : ScriptComponent
{
	[Attribute("0", UIWidgets.CheckBox, "Arm once when the game starts. Use only in an authoring world.")]
	protected bool m_bAutoRecord;

	[Attribute("@vehicle", UIWidgets.EditBox, "Exact entity name (server) or @vehicle (local player).")]
	protected string m_sTarget;

	[Attribute("60", UIWidgets.EditBox, "Maximum sampling rate. Actual times use the world clock.", "1 120")]
	protected int m_iFps;

	[Attribute("15", UIWidgets.EditBox, "Auto Record duration in seconds. Zero waits for Stop.", "0 120")]
	protected int m_iSeconds;

	[Attribute("1", UIWidgets.CheckBox, "Protect the recorded vehicle's driver or pilot during capture on the authority.")]
	protected bool m_bProtectDriver;

	[Attribute("1", UIWidgets.CheckBox, "Wait for translation or rotation before starting the clock.")]
	protected bool m_bWaitForMotion;

	protected IEntity m_Subject;
	protected IEntity m_Owned;
	protected ref array<string> m_aRows = {};
	protected string m_sState = "idle";
	protected string m_sPath;
	protected string m_sMesh;
	protected string m_sPrefab;
	protected ref array<BaseCompartmentSlot> m_aSeats = {};
	protected ref array<RST_RecordedSeat> m_aCurrent = {};
	protected ref array<ref RST_RecordedSeat> m_aHistory = {};
	protected string m_sKind;
	protected VehicleWheeledSimulation m_Wheels;
	protected VehicleHelicopterSimulation m_Rotors;
	protected SCR_ImpactEffectComponent m_ImpactSource;
	protected string m_sImpact;
	protected int m_iImpactMomentum, m_iImpactCount;
	protected bool m_bImpactChannel;
	protected string m_sSelector;
	protected int m_iRate;
	protected int m_iDuration;
	protected int m_iLast;
	protected int m_iMaxGap;
	protected float m_fArmed;
	protected float m_fStart;
	protected int m_iSlot;
	protected bool m_bWait;
	protected SCR_CharacterDamageManagerComponent m_DriverDamage;
	protected bool m_bRestoreDamage;
	protected int m_iParts;
	protected static const int PART_MS = 600000;
	protected vector m_aFirst[4];

	//------------------------------------------------------------------------------------------------
	override void OnPostInit(IEntity owner)
	{
		super.OnPostInit(owner);
		if (m_bAutoRecord)
			SetEventMask(owner, EntityEvent.INIT);
	}

	//------------------------------------------------------------------------------------------------
	override protected void EOnInit(IEntity owner)
	{
		if (!m_bAutoRecord || !GetGame().InPlayMode())
			return;
		if (m_sTarget == "@vehicle" && System.IsConsoleApp())
			return;
		if (m_sTarget != "@vehicle" && !Replication.IsServer())
			return;

		Print(StartRecording(m_sTarget, m_iFps, m_iSeconds * 1000, m_bWaitForMotion));
	}

	//------------------------------------------------------------------------------------------------
	protected bool Busy()
	{
		return m_sState == "armed" || m_sState == "recording" || m_sState == "write_failed";
	}

	//------------------------------------------------------------------------------------------------
	string Status()
	{
		string status = string.Format("state=%1 samples=%2 elapsedMs=%3 maxGapMs=%4 file=%5 mesh=%6", m_sState, m_aRows.Count(), m_iLast, m_iMaxGap, m_sPath, m_sMesh);
		bool protectedDriver = m_DriverDamage && !m_DriverDamage.IsDamageHandlingEnabled();
		return status + " durationMs=" + m_iDuration + " driverProtected=" + protectedDriver + " subjectLost=" + (m_sState == "recording" && !m_Subject) + " partsSaved=" + m_iParts + " impacts=" + m_iImpactCount;
	}

	//------------------------------------------------------------------------------------------------
	protected IEntity Resolve()
	{
		if (m_sSelector != "@vehicle")
			return GetOwner().GetWorld().FindEntityByName(m_sSelector);

		PlayerController controller = GetGame().GetPlayerController();
		if (!controller)
			return null;

		ChimeraCharacter actor = ChimeraCharacter.Cast(controller.GetControlledEntity());
		if (!actor || !actor.GetCompartmentAccessComponent())
			return null;

		return actor.GetCompartmentAccessComponent().GetVehicleIn(actor);
	}

	//------------------------------------------------------------------------------------------------
	protected string Validate(int fps, int durationMs)
	{
		if (Busy())
			return "Busy. Finish or cancel first. " + Status();
		if (!GetGame().InPlayMode())
			return "Requires Play";
		if (fps < 1 || fps > 120 || (durationMs != 0 && (durationMs < 100 || durationMs > 120000)))
			return "Expected 1-120 fps and 0 (manual stop) or 100-120000 ms";
		return "";
	}

	//------------------------------------------------------------------------------------------------
	string StartRecording(string target, int fps, int durationMs, bool waitForMotion)
	{
		string error = Validate(fps, durationMs);
		if (!error.IsEmpty())
			return error;
		if (target.IsEmpty() || (target != "@vehicle" && !Replication.IsServer()))
			return "Specify an exact entity name on the server or @vehicle locally";

		return Arm(target, fps, durationMs, waitForMotion);
	}

	//------------------------------------------------------------------------------------------------
	protected string Arm(string selector, int fps, int durationMs, bool waitForMotion)
	{
		m_aRows.Clear();
		m_aSeats.Clear();
		m_aCurrent.Clear();
		m_aHistory.Clear();
		m_sState = "armed";
		m_sPath = "";
		m_sMesh = "-";
		m_sPrefab = "";
		m_sKind = "";
		m_Wheels = null;
		m_Rotors = null;
		m_sSelector = selector;
		m_iRate = fps;
		m_iDuration = durationMs;
		m_iParts = 0;
		m_bImpactChannel = false;
		m_iImpactCount = 0;
		m_iImpactMomentum = 0;
		m_sImpact = "";
		m_iLast = 0;
		m_iMaxGap = 0;
		m_iSlot = 0;
		m_bWait = waitForMotion;
		m_fArmed = GetOwner().GetWorld().GetWorldTime();
		GetGame().GetCallqueue().CallLater(Tick, 0, true);
		Tick();
		return Status();
	}

	//------------------------------------------------------------------------------------------------
	protected string XYZ(vector v)
	{
		return v[0].ToString(-1, 6) + " " + v[1].ToString(-1, 6) + " " + v[2].ToString(-1, 6);
	}

	//------------------------------------------------------------------------------------------------
	protected void IdentifyVehicle(IEntity subject)
	{
		if (!subject.GetPrefabData())
			return;
		m_Wheels = VehicleWheeledSimulation.Cast(subject.FindComponent(VehicleWheeledSimulation));
		m_Rotors = VehicleHelicopterSimulation.Cast(subject.FindComponent(VehicleHelicopterSimulation));
		if (m_Wheels)
			m_sKind = "car";
		else if (m_Rotors && m_Rotors.RotorCount() > 0)
			m_sKind = "heli";
		else
			return;

		m_sPrefab = subject.GetPrefabData().GetPrefabName();
		m_ImpactSource = SCR_ImpactEffectComponent.Cast(subject.FindComponent(SCR_ImpactEffectComponent));
		if (m_ImpactSource)
		{
			m_bImpactChannel = true;
			m_ImpactSource.RST_OnImpactSound().Insert(CaptureImpact);
		}
		BaseCompartmentManagerComponent manager = BaseCompartmentManagerComponent.Cast(subject.FindComponent(BaseCompartmentManagerComponent));
		if (!manager)
			return;

		manager.GetCompartments(m_aSeats);
		m_aCurrent.Resize(m_aSeats.Count());
	}

	//------------------------------------------------------------------------------------------------
	protected void ReleaseDriver()
	{
		if (m_DriverDamage && m_bRestoreDamage)
			m_DriverDamage.EnableDamageHandling(true);
		m_DriverDamage = null;
		m_bRestoreDamage = false;
	}

	//------------------------------------------------------------------------------------------------
	//! Follow the primary control seat independently of the player who started the take.
	protected void ProtectDriver()
	{
		if (!m_bProtectDriver || !Replication.IsServer())
			return;
		Vehicle vehicle = Vehicle.Cast(m_Subject);
		SCR_CharacterDamageManagerComponent damage;
		if (vehicle)
		{
			IEntity pilot = vehicle.GetPilot();
			if (pilot)
				damage = SCR_CharacterDamageManagerComponent.Cast(pilot.FindComponent(SCR_CharacterDamageManagerComponent));
		}
		if (damage != m_DriverDamage)
		{
			ReleaseDriver();
			m_DriverDamage = damage;
		}
		if (damage && damage.IsDamageHandlingEnabled())
		{
			damage.EnableDamageHandling(false);
			m_bRestoreDamage = true;
		}
	}

	//------------------------------------------------------------------------------------------------
	protected void CaptureCrew(int ms)
	{
		foreach (int index, BaseCompartmentSlot seat : m_aSeats)
		{
			IEntity actor = null;
			if (seat)
				actor = seat.GetOccupant();
			RST_RecordedSeat current = m_aCurrent[index];
			if (current)
			{
				if (actor && actor == current.m_Occupant)
					continue;
				current.m_iUntil = ms;
				current.m_Occupant = null;
				m_aCurrent[index] = null;
			}
			if (!actor || !actor.GetPrefabData())
				continue;

			ResourceName prefab = actor.GetPrefabData().GetPrefabName();
			if (prefab.IsEmpty())
				continue;

			RST_RecordedSeat rider = new RST_RecordedSeat();
			rider.m_sSeat = seat.GetCompartmentName();
			rider.m_iIndex = 0;
			for (int prior = 0; prior < index; prior++)
			{
				if (m_aSeats[prior] && m_aSeats[prior].GetCompartmentName() == rider.m_sSeat)
					rider.m_iIndex++;
			}
			rider.m_iFrom = ms;
			rider.m_sPrefab = prefab;
			rider.m_Occupant = actor;
			m_aCurrent[index] = rider;
			m_aHistory.Insert(rider);
		}
	}

	//------------------------------------------------------------------------------------------------
	//! Retain the strongest contact between samples. Offset is vehicle-local, stored in millimetres.
	protected void CaptureImpact(SCR_EImpactSoundEvent eventIndex, vector offset, int surface, float collisionDM)
	{
		int momentum = Math.Round(Math.Clamp(collisionDM, 1, 100000000));
		if (momentum <= m_iImpactMomentum || m_sState != "recording")
			return;
		m_iImpactMomentum = momentum;
		m_sImpact = string.Format(" %1 %2 %3 %4 %5 %6", eventIndex + 1, surface, momentum,
			Math.Round(offset[0] * 1000), Math.Round(offset[1] * 1000), Math.Round(offset[2] * 1000));
	}

	//------------------------------------------------------------------------------------------------
	protected string DriveSample()
	{
		if (m_sPrefab.IsEmpty())
			return "";

		int engine, rpm, throttle, steer, brake, gear, clutch, hand;
		if (m_Wheels)
		{
			if (m_Wheels.EngineIsOn())
				engine = 1;
			rpm = Math.Max(0, Math.Round(m_Wheels.EngineGetRPM()));
			throttle = Math.Round(m_Wheels.GetThrottle() * 100);
			steer = Math.Round(m_Wheels.GetSteering() * 100);
			brake = Math.Round(m_Wheels.GetBrake() * 100);
			gear = m_Wheels.GetGear();
			clutch = Math.Round(m_Wheels.GetClutch() * 100);
			if (m_Wheels.IsHandbrakeOn())
				hand = 1;
		}
		else if (m_Rotors)
		{
			if (m_Rotors.EngineIsOn())
			{
				engine = 1;
				throttle = 100;
			}
			rpm = Math.Round(Math.AbsFloat(m_Rotors.RotorGetRPM(0)));
		}

		string row = string.Format(" %1 %2 %3 %4 %5 %6 %7 %8", engine, rpm, throttle, steer, brake, gear, clutch, hand);
		if (!m_bImpactChannel)
			return row;
		if (m_iImpactMomentum == 0)
			return row + " 0";
		m_iImpactCount++;
		m_iImpactMomentum = 0;
		row += m_sImpact;
		m_sImpact = "";
		return row;
	}

	//------------------------------------------------------------------------------------------------
	protected void Sample(int ms, vector pose[4])
	{
		float scale = pose[0].Length();
		if (scale <= 0)
			return;

		if (!m_aSeats.IsEmpty())
			CaptureCrew(ms);

		string position = XYZ(pose[3]);
		for (int i = 0; i < 3; i++)
			pose[i] = pose[i] / scale;

		m_aRows.Insert(ms.ToString() + " " + position + " " + XYZ(Math3D.MatrixToAngles(pose)) + " " + scale.ToString(-1, 6) + DriveSample());
		m_iMaxGap = Math.Max(m_iMaxGap, ms - m_iLast);
		m_iLast = ms;
	}

	//------------------------------------------------------------------------------------------------
	protected void Tick()
	{
		float now = GetOwner().GetWorld().GetWorldTime();
		vector pose[4];
		if (m_sState == "armed")
		{
			if (m_iDuration > 0 && now - m_fArmed > 300000)
			{
				Release("timed_out");
				return;
			}

			IEntity entity = m_Owned;
			if (!entity)
				entity = Resolve();
			if (entity != m_Subject)
			{
				m_Subject = entity;
				if (entity)
				{
					entity.GetWorldTransform(m_aFirst);
					m_fStart = now;
				}
			}
			if (!entity)
				return;

			entity.GetWorldTransform(pose);
			if (m_bWait && vector.Distance(pose[3], m_aFirst[3]) < 0.025 && vector.Distance(pose[0], m_aFirst[0]) < 0.01 && vector.Distance(pose[2], m_aFirst[2]) < 0.01)
			{
				m_fStart = now;
				return;
			}

			if (entity.GetVObject())
				m_sMesh = entity.GetVObject().GetResourceName();
			IdentifyVehicle(entity);
			m_sState = "recording";
			Sample(0, m_aFirst);
			Print("RST Motion " + Status());
		}

		if (m_sState != "recording")
			return;
		// Resolve only while arming. Death, ejection or a new vehicle cannot redirect the take.
		ProtectDriver();
		int ms = Math.Round(now - m_fStart);
		bool expired = m_iDuration > 0 && ms >= m_iDuration;
		if (!m_Subject)
		{
			if (expired)
				Finish();
			return;
		}

		// Bound memory without ending a manual session. Repeat the boundary pose in the next file.
		if (m_iDuration == 0 && m_aRows.Count() >= 2 && (ms >= PART_MS || m_aHistory.Count() + m_aSeats.Count() > 128))
		{
			if (!WriteTake())
			{
				Release("write_failed");
				return;
			}
			m_iParts++;
			m_fStart += m_iLast;
			ms -= m_iLast;
			string last = m_aRows[m_aRows.Count() - 1];
			m_aRows.Clear();
			int space = last.IndexOf(" ");
			// Do not repeat a boundary impact in the next part.
			if (m_bImpactChannel)
			{
				array<string> fields = {};
				last.Split(" ", fields, false);
				last = fields[0];
				for (int field = 1; field < 16; field++)
					last += " " + fields[field];
				last += " 0";
			}
			m_aRows.Insert("0" + last.Substring(space, last.Length() - space));
			array<ref RST_RecordedSeat> continuing = {};
			foreach (RST_RecordedSeat rider : m_aCurrent)
			{
				if (!rider)
					continue;
				rider.m_iFrom = 0;
				continuing.Insert(rider);
			}
			m_aHistory = continuing;
			m_iLast = 0;
			m_iSlot = 0;
			m_iMaxGap = 0;
		}
		int slot = Math.Floor(ms * m_iRate / 1000.0);
		if (ms > m_iLast && (slot > m_iSlot || expired))
		{
			m_iSlot = slot;
			m_Subject.GetWorldTransform(pose);
			Sample(ms, pose);
		}
		if (expired)
			Finish();
	}

	//------------------------------------------------------------------------------------------------
	protected void Release(string state)
	{
		ReleaseDriver();
		if (m_ImpactSource)
			m_ImpactSource.RST_OnImpactSound().Remove(CaptureImpact);
		m_ImpactSource = null;
		if (GetGame() && GetGame().GetCallqueue())
			GetGame().GetCallqueue().Remove(Tick);
		if (m_Owned)
			delete m_Owned;

		m_Owned = null;
		m_aSeats.Clear();
		m_aCurrent.Clear();
		foreach (RST_RecordedSeat rider : m_aHistory)
			rider.m_Occupant = null;
		m_Subject = null;
		m_Wheels = null;
		m_Rotors = null;
		m_sState = state;
		Print("RST Motion " + Status());
	}

	//------------------------------------------------------------------------------------------------
	string Cancel()
	{
		if (Busy())
		{
			m_aRows.Clear();
			Release("cancelled");
		}
		return Status();
	}

	//------------------------------------------------------------------------------------------------
	string Finish()
	{
		if (!Busy())
			return Status();

		// Preserve the last observed pose on a manual stop between scheduled samples.
		if (m_sState == "recording" && m_Subject && m_Subject.GetWorld() && GetGame() && GetGame().InPlayMode())
		{
			int ms = Math.Round(m_Subject.GetWorld().GetWorldTime() - m_fStart);
			if (ms > m_iLast && (m_iDuration == 0 || m_iLast < m_iDuration))
			{
				vector pose[4];
				m_Subject.GetWorldTransform(pose);
				Sample(ms, pose);
			}
		}
		if (m_aRows.Count() < 2)
		{
			if (m_iParts > 0)
				Release("saved");
			else
				Release("too_short");
			return Status();
		}
		if (WriteTake())
			Release("saved");
		else
			Release("write_failed");
		return Status();
	}

	//------------------------------------------------------------------------------------------------
	protected string TakeStem()
	{
		return "$profile:RST_Motion_" + System.GetUnixTime().ToString() + "_";
	}

	//------------------------------------------------------------------------------------------------
	protected bool WriteTake()
	{
		string stem = TakeStem();
		int index = 0;
		m_sPath = stem + "0.txt";
		while (FileIO.FileExists(m_sPath))
		{
			index++;
			m_sPath = stem + index.ToString() + ".txt";
		}

		FileHandle file = FileIO.OpenFile(m_sPath, FileMode.WRITE);
		if (!file)
			return false;

		string header = m_sMesh + "|" + m_iRate.ToString() + "|" + m_aRows.Count().ToString();
		if (m_sPrefab.IsEmpty())
			file.WriteLine("RST1|" + header);
		else
		{
			string version = "RST3";
			if (m_bImpactChannel)
				version = "RST4";
			file.WriteLine(version + "|" + header + "|" + m_sPrefab + "|" + m_sKind + "|" + m_aHistory.Count().ToString());
		}
		foreach (string row : m_aRows)
			file.WriteLine(row);
		foreach (RST_RecordedSeat rider : m_aHistory)
			file.WriteLine(rider.Encode());
		file.Close();

		return true;
	}

	//------------------------------------------------------------------------------------------------
#ifdef WORKBENCH
	protected Physics MakeBody(float mass, string shape, ResourceName surface)
	{
		if (shape == "mesh")
		{
			Physics body = Physics.CreateDynamic(m_Owned, mass, -1);
			if (body)
				SCR_PhysicsHelper.RemapInteractionLayer(body, EPhysicsLayerDefs.Static, EPhysicsLayerDefs.Dynamic);
			return body;
		}

		// Scenery often has a concave triangle mesh unsuitable for dynamic contacts.
		vector low, high;
		m_Owned.GetBounds(low, high);
		vector size = high - low;
		vector center = (low + high) * 0.5;
		float shortest = Math.Min(size[0], Math.Min(size[1], size[2]));
		if (shortest < 0.02 || size.Length() > 100)
			return null;

		PhysicsGeom geom;
		if (shape == "box")
			geom = PhysicsGeom.CreateBox(size);
		else if (shape == "sphere")
			geom = PhysicsGeom.CreateSphere(shortest * 0.5);
		if (!geom)
			return null;

		if (surface.IsEmpty())
			surface = "{D745FD8FC67DB26A}Common/Materials/Game/stone.gamemat";
		ref PhysicsGeomDef geoms[] = {PhysicsGeomDef("Proxy", geom, surface, EPhysicsLayerDefs.Dynamic)};
		geoms[0].Frame[3] = center;
		Physics proxy = Physics.CreateDynamicEx(m_Owned, center, mass, geoms);
		if (proxy)
			proxy.EnableCCD(shortest * 0.4, shortest * 0.3);
		return proxy;
	}
#endif

	//------------------------------------------------------------------------------------------------
	string Drop(string mesh, vector position, vector angles, vector velocity, vector spin, float mass, int fps, int durationMs, string shape)
	{
		return DropProp(mesh, position, angles, velocity, spin, mass, fps, durationMs, shape, "");
	}

	//------------------------------------------------------------------------------------------------
	string DropProp(string mesh, vector position, vector angles, vector velocity, vector spin, float mass, int fps, int durationMs, string shape, ResourceName surface)
	{
#ifdef WORKBENCH
		string error = Validate(fps, durationMs);
		if (!error.IsEmpty())
			return error;
		if (!Replication.IsServer())
			return "Drop requires server Play";
		if (mass < 0.01 || mass > 100000 || velocity.Length() > 100 || spin.Length() > 100)
			return "Invalid mass, speed or spin";
		if (shape != "mesh" && shape != "box" && shape != "sphere")
			return "Invalid collision shape";
		if (shape != "mesh" && !surface.IsEmpty() && !surface.GetPath().EndsWith(".gamemat"))
			return "Invalid contact material";
		if (!mesh.EndsWith(".xob") && !mesh.EndsWith(".et"))
			return "Select a model or prop prefab";

		// Use only the root model, as stored in the take. Never instantiate prefab logic.
		ResourceName model;
		string remap;
		if (!SCR_Global.GetModelAndRemapFromResource(mesh, model, remap) || !model.GetPath().EndsWith(".xob"))
			return "No root model. Pick an XOB";
		Resource asset = Resource.Load(model);
		if (!asset || !asset.IsValid() || !asset.GetResource() || !asset.GetResource().ToVObject())
			return "Invalid mesh";

		m_Owned = GetGame().SpawnEntity(GenericEntity, GetOwner().GetWorld());
		if (!m_Owned)
			return "Spawn failed";

		vector pose[4];
		Math3D.AnglesToMatrix(angles, pose);
		pose[3] = position;
		m_Owned.SetObject(asset.GetResource().ToVObject(), "");
		m_Owned.SetFlags(EntityFlags.VISIBLE);
		m_Owned.SetTransform(pose);
		m_Owned.Update();
		Physics body = MakeBody(mass, shape, surface);
		if (!body || body.GetNumGeoms() == 0 || !body.HasInteractionEnabled(EPhysicsLayerDefs.Terrain))
		{
			delete m_Owned;
			m_Owned = null;
			if (shape == "mesh")
				return "No collision. Try Box";
			return "Cannot fit collision shape";
		}

		body.SetActive(ActiveState.ACTIVE);
		body.SetVelocity(velocity);
		body.SetAngularVelocity(spin);
		return Arm("", fps, durationMs, false);
#else
		return "Drop requires Workbench";
#endif
	}

	//------------------------------------------------------------------------------------------------
	override protected void OnDelete(IEntity owner)
	{
		if (Busy())
			Finish();
		super.OnDelete(owner);
	}
}
