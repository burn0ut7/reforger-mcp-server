#ifdef WORKBENCH
[BaseContainerProps(), BaseContainerCustomStringTitleField("m_sName")]
class RST_DropProp
{
	[Attribute("", UIWidgets.EditBox, "Short name in the recorder. Defaults to the asset name.")]
	string m_sName;

	[Attribute("", UIWidgets.ResourcePickerThumbnail, "Model or prop prefab. Uses its root mesh only.", "et xob")]
	ResourceName m_sModel;

	[Attribute("25", UIWidgets.EditBox, "Mass in kilograms.", "0.01 100000")]
	float m_fMass;

	[Attribute("1", UIWidgets.ComboBox, "Dynamic collision shape.", enums: {ParamEnum("Embedded", "0"), ParamEnum("Box", "1"), ParamEnum("Sphere", "2")})]
	int m_iShape;

	[Attribute("", UIWidgets.ResourceNamePicker, "Contact material for Box or Sphere. Leave empty for stone.", "gamemat")]
	ResourceName m_sSurface;

	[Attribute("0 0 0", UIWidgets.Coords, "Starting yaw, pitch and roll in degrees.")]
	vector m_vAngles;

	[Attribute("0 0 0", UIWidgets.Coords, "Initial world velocity in metres per second. Y is up.")]
	vector m_vVelocity;

	[Attribute("0 0 0", UIWidgets.Coords, "Initial spin around world axes in radians per second.")]
	vector m_vSpin;

	//------------------------------------------------------------------------------------------------
	string Shape()
	{
		if (m_iShape == 0)
			return "mesh";
		if (m_iShape == 2)
			return "sphere";
		return "box";
	}

	//------------------------------------------------------------------------------------------------
	string Label()
	{
		string label = m_sName;
		if (label.IsEmpty())
			label = RST_StudioTake.Label(m_sModel);
		if (label.Length() > 20)
			label = label.Substring(0, 19) + "…";
		return "Drop " + label;
	}
}

//! Optional local Workbench authoring console. One per world, never attached to a subject.
modded class RST_MotionRecorderComponent
{
	[Attribute("1", UIWidgets.CheckBox, "Local recording panel in Workbench Play. F7 expands the controls.")]
	protected bool m_bRST_Studio;

	[Attribute("", UIWidgets.Object, "Reusable props shown in F7 Source order. Add an entry for each model or variation.", category: "Prop drops")]
	protected ref array<ref RST_DropProp> m_aDropProps;

	[Attribute("", UIWidgets.ResourcePickerThumbnail, "Optional single prop. Uses the same defaults as Copy prop.", "et xob", category: "Prop drops")]
	protected ResourceName m_sRST_DropMesh;

	[Attribute("100", UIWidgets.EditBox, "Copied or single prop mass in kg.", "0.01 100000", category: "Prop drops")]
	protected float m_fRST_Mass;

	[Attribute("1", UIWidgets.ComboBox, "Copied or single prop collision.", enums: {ParamEnum("Embedded", "0"), ParamEnum("Box", "1"), ParamEnum("Sphere", "2")}, category: "Prop drops")]
	protected int m_iRST_Shape;

	protected ref array<ref RST_DropProp> m_RST_Props = {};
	protected ref RST_DropProp m_RST_Copied;
	protected static const int RST_COPY = 4;
	protected static const int RST_FIRST_PROP = 5;
	protected Widget m_RST_Hud;
	protected ref RST_StudioTake m_RST_Take;
	protected ref RST_TimelinePlayer m_RST_Preview;
	protected ref array<string> m_RST_Files = {};
	protected ref array<int> m_RST_Limits = {0, 5, 15, 30, 60, 90, 120};
	protected ref array<int> m_RST_Heights = {2, 5, 10, 20, 40, 80};
	protected int m_RST_Source, m_RST_Row, m_RST_Limit, m_RST_Height = 2;
	protected bool m_RST_Expanded, m_RST_Move, m_RST_Aimed;
	protected IEntity m_RST_Pin;
	protected string m_RST_OpenedPath, m_RST_Notice;
	protected float m_RST_Draw, m_RST_Until;
	protected vector m_RST_Offset;
	protected bool m_RST_HasOffset;
	protected static const string RST_TOGGLE = "RST_ToggleMotionStudio";
	protected InputManager m_RST_Input;
	protected int m_RST_Presses;
	protected bool m_RST_Pending;
	protected Widget m_RST_Mini, m_RST_Drag;
	protected SCR_ConfigurableDialogUiProxy m_RST_Menu;

	//------------------------------------------------------------------------------------------------
	override void OnPostInit(IEntity owner)
	{
		super.OnPostInit(owner);
		if (m_bRST_Studio)
			SetEventMask(owner, EntityEvent.INIT);
	}

	//------------------------------------------------------------------------------------------------
	override protected void EOnInit(IEntity owner)
	{
		super.EOnInit(owner);
		if (!m_bRST_Studio || !GetGame().InPlayMode() || System.IsConsoleApp())
			return;
		GetGame().GetCallqueue().CallLater(RST_Setup, 300);
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Setup()
	{
		if (m_RST_Hud || !GetGame().GetWorkspace())
			return;
		m_RST_Hud = GetGame().GetWorkspace().CreateWidgets("{C4A7CD5AE6FA1203}UI/layouts/RST_MotionStudio.layout");
		if (!m_RST_Hud)
		{
			Print("Motion Studio layout missing", LogLevel.ERROR);
			return;
		}
		m_RST_Mini = m_RST_Hud;
		if (m_aDropProps)
		{
			foreach (RST_DropProp prop : m_aDropProps)
			{
				if (prop && !prop.m_sModel.IsEmpty())
					m_RST_Props.Insert(prop);
			}
		}
		if (!m_sRST_DropMesh.IsEmpty())
			m_RST_Props.Insert(RST_SingleProp(m_sRST_DropMesh));
		m_RST_Mini.SetVisible(RST_CanShow());
		m_RST_Input = GetGame().GetInputManager();
		if (m_RST_Input)
			m_RST_Input.AddActionListener(RST_TOGGLE, EActionTrigger.DOWN, RST_Toggle);
		RST_Wire("Open");
		RST_Wire("Finish");
		RST_Refresh("");
		GetGame().GetCallqueue().CallLater(RST_Tick, 0, true);
	}

	//------------------------------------------------------------------------------------------------
	override protected void OnDelete(IEntity owner)
	{
		if (GetGame() && GetGame().GetCallqueue())
		{
			GetGame().GetCallqueue().Remove(RST_Setup);
			GetGame().GetCallqueue().Remove(RST_Tick);
		}
		if (m_RST_Input)
			m_RST_Input.RemoveActionListener(RST_TOGGLE, EActionTrigger.DOWN, RST_Toggle);
		RST_Clear();
		if (m_RST_Menu && GetGame() && GetGame().GetMenuManager())
			GetGame().GetMenuManager().CloseMenu(m_RST_Menu);
		if (m_RST_Mini)
			m_RST_Mini.RemoveFromHierarchy();
		super.OnDelete(owner);
	}

	//------------------------------------------------------------------------------------------------
	override protected IEntity Resolve()
	{
		if (m_sSelector == "@pinned")
			return m_RST_Pin;
		return super.Resolve();
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Clear()
	{
		if (m_RST_Preview)
			m_RST_Preview.Stop();
		m_RST_Preview = null;
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Message(string message)
	{
		m_RST_Notice = message;
		m_RST_Until = GetOwner().GetWorld().GetWorldTime() + 3400;
	}

	//------------------------------------------------------------------------------------------------
	protected bool RST_Open(string path)
	{
		RST_StudioTake take = new RST_StudioTake();
		if (!take.Load(path))
		{
			RST_Message("Unreadable take");
			return false;
		}
		RST_Clear();
		m_RST_Take = take;
		m_RST_HasOffset = false;
		return true;
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Refresh(string preferred)
	{
		array<string> files = {};
		FileIO.FindFiles(files.Insert, "$profile:", ".txt");
		m_RST_Files.Clear();
		foreach (string path : files)
		{
			string full = path;
			full.Replace("$profile:/", "$profile:");
			if (full.StartsWith("RST_Motion_"))
				full = "$profile:" + full;
			if (full.StartsWith("$profile:RST_Motion_") && full.EndsWith(".txt") && !full.Contains("/") && !full.Contains("\\"))
				m_RST_Files.Insert(full);
		}
		m_RST_Files.Sort();
		if (!preferred.IsEmpty())
		{
			if (!m_RST_Files.Contains(preferred))
				m_RST_Files.Insert(preferred);
			RST_Open(preferred);
		}
		else if (!m_RST_Files.IsEmpty())
		{
			for (int i = m_RST_Files.Count() - 1; i >= 0; i--)
			{
				if (RST_Open(m_RST_Files[i]))
					break;
			}
		}
	}

	//------------------------------------------------------------------------------------------------
	protected bool RST_Aim(out vector point, out IEntity hit)
	{
		BaseWorld world = GetOwner().GetWorld();
		vector view[4];
		world.GetCurrentCamera(view);
		TraceParam ray = new TraceParam();
		ray.Flags = TraceFlags.ENTS | TraceFlags.WORLD;
		ray.Start = view[3] + view[2] * 0.4;
		ray.End = view[3] + view[2] * 1000;
		PlayerController pc = GetGame().GetPlayerController();
		if (pc)
			ray.Exclude = pc.GetControlledEntity();
		float t = world.TraceMove(ray, null);
		if (t >= 1 || t <= 0)
			return false;
		point = vector.Lerp(ray.Start, ray.End, t);
		hit = ray.TraceEnt;
		return true;
	}

	//------------------------------------------------------------------------------------------------
	protected bool RST_Pin()
	{
		IEntity hit;
		vector point;
		if (!RST_Aim(point, hit) || !hit)
			return false;
		IEntity root = hit.GetRootParent();
		if (root && root.IsInherited(Vehicle))
			hit = root;
		if (!hit.IsInherited(Vehicle) && (!hit.GetVObject() || hit.IsInherited(ChimeraCharacter)))
			return false;
		m_RST_Pin = hit;
		return true;
	}

	//------------------------------------------------------------------------------------------------
	protected RST_DropProp RST_SingleProp(ResourceName model)
	{
		RST_DropProp prop = new RST_DropProp();
		prop.m_sModel = model;
		prop.m_fMass = m_fRST_Mass;
		prop.m_iShape = m_iRST_Shape;
		return prop;
	}

	//------------------------------------------------------------------------------------------------
	protected int RST_SourceCount()
	{
		int count = RST_FIRST_PROP + m_RST_Props.Count();
		if (!m_sTarget.IsEmpty() && m_sTarget != "@vehicle")
			count++;
		return count;
	}

	//------------------------------------------------------------------------------------------------
	protected RST_DropProp RST_Prop()
	{
		int index = m_RST_Source - RST_FIRST_PROP;
		if (index < 0 || index >= m_RST_Props.Count())
			return null;
		return m_RST_Props[index];
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_CopyProp()
	{
		vector point;
		IEntity hit;
		if (!RST_Aim(point, hit) || !hit || !hit.GetVObject() || hit.IsInherited(ChimeraCharacter) || hit.IsInherited(Vehicle))
		{
			RST_Message("Aim at a prop");
			return;
		}
		ResourceName model = hit.GetVObject().GetResourceName();
		if (model.IsEmpty() || !model.GetPath().EndsWith(".xob"))
		{
			RST_Message("No model on this prop");
			return;
		}
		if (!m_RST_Copied)
		{
			m_RST_Copied = RST_SingleProp(model);
			m_RST_Props.Insert(m_RST_Copied);
		}
		m_RST_Copied.m_sModel = model;
		m_RST_Copied.m_vAngles = hit.GetYawPitchRoll();
		m_RST_Source = RST_FIRST_PROP + m_RST_Props.Find(m_RST_Copied);
		RST_Message("Copied. Aim at drop point");
		if (m_RST_Expanded)
			RST_Panel();
	}

	//------------------------------------------------------------------------------------------------
	protected bool RST_DropMode()
	{
		return m_RST_Source == 2 || m_RST_Source == 3 || m_RST_Source == RST_COPY || RST_Prop() != null;
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Record()
	{
		if (m_sState == "recording" || m_sState == "write_failed")
		{
			Finish();
			return;
		}
		if (m_sState == "armed")
		{
			Cancel();
			RST_Message("Arm cancelled");
			return;
		}
		if (m_RST_Source == RST_COPY)
		{
			RST_CopyProp();
			return;
		}
		RST_Clear();
		int limit = 1000 * m_RST_Limits[m_RST_Limit];
		string result;
		if (RST_DropMode())
		{
			IEntity hit;
			vector point;
			if (!RST_Aim(point, hit))
			{
				RST_Message("Aim at a clear surface");
				return;
			}
			point[1] = point[1] + m_RST_Heights[m_RST_Height];
			string mesh = "{41C0A899269E25F8}Assets/Rocks/Granite/GraniteBoulder_01.xob";
			string shape = "box";
			float mass = 350;
			if (m_RST_Source == 3)
			{
				mesh = "{CEC8A3DF893B9C96}Assets/Props/Crates/BoxWooden_01.xob";
				shape = "mesh";
				mass = 25;
			}
			RST_DropProp prop = RST_Prop();
			if (prop)
			{
				result = DropProp(prop.m_sModel, point, prop.m_vAngles, prop.m_vVelocity, prop.m_vSpin, prop.m_fMass, m_iFps, limit, prop.Shape(), prop.m_sSurface);
			}
			else
				result = Drop(mesh, point, vector.Zero, vector.Zero, vector.Zero, mass, m_iFps, limit, shape);
		}
		else
		{
			string target = "@vehicle";
			if (m_RST_Source == 1)
			{
				if (!RST_Pin())
				{
					RST_Message("Aim at a vehicle or prop");
					return;
				}
				target = "@pinned";
			}
			if (m_RST_Source >= RST_FIRST_PROP)
				target = m_sTarget;
			result = StartRecording(target, m_iFps, limit, m_RST_Move);
		}
		if (!Busy())
		{
			Print("Motion Studio " + result);
			if (RST_DropMode())
				RST_Message(result);
			else
				RST_Message("Capture failed. Check source");
		}
		else if (m_RST_Expanded)
			RST_Panel();
	}

	//------------------------------------------------------------------------------------------------
	protected bool RST_Show(bool play)
	{
		if (!m_RST_Take)
		{
			RST_Message("No take selected");
			return false;
		}
		if (Busy())
		{
			RST_Message("Stop recording first");
			return false;
		}
		RST_StudioTake take = m_RST_Take;
		if (!m_RST_Preview)
		{
			m_RST_Preview = take.Build();
			if (!m_RST_Preview)
			{
				RST_Message("Missing model");
				return false;
			}
			vector offset = vector.Zero;
			if (m_RST_Aimed)
			{
				if (!m_RST_HasOffset)
				{
					vector point;
					IEntity hit;
					if (!RST_Aim(point, hit))
					{
						RST_Clear();
						RST_Message("Aim at preview location");
						return false;
					}
					vector start = m_RST_Preview.m_aTracks[0].m_aKeys[0].m_vPosition;
					m_RST_Offset = point - start;
					m_RST_Offset[1] = point[1] - GetOwner().GetWorld().GetSurfaceY(start[0], start[2]);
					m_RST_HasOffset = true;
				}
				offset = m_RST_Offset;
			}
			if (!m_RST_Preview.Bind(offset))
			{
				RST_Clear();
				RST_Message("Preview unavailable");
				return false;
			}
		}
		if (play && take.m_iCursor >= take.m_iOut)
			take.m_iCursor = take.m_iIn;
		int ms = take.m_aTimes[take.m_iCursor] - take.m_aTimes[take.m_iIn];
		if (!m_RST_Preview.Seek(ms) || (play && !m_RST_Preview.Resume()))
		{
			RST_Clear();
			RST_Message("Playback failed");
			return false;
		}
		return true;
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Edit(int direction)
	{
		bool apply = direction == 0;
		if (apply)
			direction = 1;
		if (m_RST_Row == 0)
		{
			int choices = RST_SourceCount();
			m_RST_Source = (m_RST_Source + direction + choices) % choices;
			m_RST_Pin = null;
			return;
		}
		if (m_RST_Row == 1)
		{
			if (RST_DropMode())
				m_RST_Height = (m_RST_Height + direction + 6) % 6;
			else
				m_RST_Move = !m_RST_Move;
			return;
		}
		if (m_RST_Row == 2)
		{
			int count = m_RST_Limits.Count();
			m_RST_Limit = (m_RST_Limit + direction + count) % count;
			return;
		}
		if (m_RST_Row == 3)
		{
			if (apply || !m_RST_Take || m_RST_Files.IsEmpty())
				RST_Refresh("");
			else
			{
				int index = m_RST_Files.Find(m_RST_Take.m_sPath);
				int count = m_RST_Files.Count();
				RST_Open(m_RST_Files[(index + count + direction) % count]);
			}
			return;
		}
		if (!m_RST_Take)
		{
			RST_Message("No saved takes");
			return;
		}
		RST_StudioTake t = m_RST_Take;
		if (m_RST_Row == 4)
		{
			RST_Clear();
			m_RST_Aimed = !m_RST_Aimed;
			m_RST_HasOffset = false;
			return;
		}
		if (m_RST_Row == 6)
		{
			if (!apply)
				t.m_iCursor = Math.Clamp(t.m_iCursor + direction, t.m_iIn, t.m_iOut);
			RST_Show(false);
			return;
		}
		if (m_RST_Row == 7 || m_RST_Row == 8)
		{
			RST_Clear();
			m_RST_HasOffset = false;
			int boundary = t.m_iCursor;
			if (m_RST_Row == 7)
			{
				if (!apply)
					boundary = t.m_iIn + direction;
				t.m_iIn = Math.Clamp(boundary, 0, t.m_iOut - 1);
				t.m_iCursor = t.m_iIn;
			}
			else
			{
				if (!apply)
					boundary = t.m_iOut + direction;
				t.m_iOut = Math.Clamp(boundary, t.m_iIn + 1, t.m_aTimes.Count() - 1);
				t.m_iCursor = t.m_iOut;
			}
			RST_Show(false);
			return;
		}
		if (m_RST_Row == 9 && apply)
		{
			if (t.m_iIn == 0 && t.m_iOut == t.m_aTimes.Count() - 1)
			{
				RST_Message("Already saved");
				return;
			}
			string copy = t.SaveCopy();
			if (copy.IsEmpty())
				RST_Message("Save failed");
			else
			{
				RST_Refresh(copy);
				if (m_RST_Take.m_sPath == copy)
					RST_Message("Cut saved");
			}
		}
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Action(string op, int value)
	{
		m_RST_Notice = "";
		switch (op)
		{
			case "panel":
				RST_Panel();
				return;
			case "record":
				RST_Record();
				return;
			case "stop":
				if (Busy())
					RST_Record();
				else
				{
					RST_Clear();
					m_RST_HasOffset = false;
					if (m_RST_Take)
						m_RST_Take.m_iCursor = m_RST_Take.m_iIn;
				}
				return;

		}
		if (Busy())
		{
			RST_Message("Stop capture first");
			return;
		}
		switch (op)
		{
			case "left":
				RST_Edit(-1);
				return;
			case "right":
				RST_Edit(1);
				return;
			case "apply":
				RST_Edit(0);
				return;
			case "latest":
				RST_Refresh("");
				return;
			case "source":
				if (value < 0 || value >= RST_SourceCount())
				{
					RST_Message("Invalid source");
					return;
				}
				m_RST_Source = value;
				m_RST_Pin = null;
				return;
			case "play":
				if (m_RST_Preview && m_RST_Preview.m_sState == "playing")
					m_RST_Preview.Pause();
				else
					RST_Show(true);
				return;
			case "pause":
				if (m_RST_Preview)
					m_RST_Preview.Pause();
				return;
		}
		if (!m_RST_Take)
		{
			RST_Message("No take");
			return;
		}
		RST_StudioTake t = m_RST_Take;
		switch (op)
		{
			case "take":
				if (value >= 0 && value < m_RST_Files.Count())
					RST_Open(m_RST_Files[m_RST_Files.Count() - 1 - value]);
				else
					RST_Message("Take out of range");
				return;
			case "reset":
				RST_Open(t.m_sPath);
				return;
			case "replay":
				t.m_iCursor = t.m_iIn;
				RST_Show(true);
				return;
			case "save":
				m_RST_Row = 9;
				RST_Edit(0);
				return;
			case "in":
			case "out":
			case "seek":
				if (value < 0 || value > t.m_aTimes[t.m_aTimes.Count() - 1])
				{
					RST_Message("Time out of range");
					return;
				}
				int index = t.Nearest(value);
				if (op == "seek")
				{
					t.m_iCursor = Math.Clamp(index, t.m_iIn, t.m_iOut);
					RST_Show(false);
					return;
				}
				if ((op == "in" && index >= t.m_iOut) || (op == "out" && index <= t.m_iIn))
				{
					RST_Message("Invalid trim range");
					return;
				}
				t.m_iCursor = index;
				m_RST_Row = 7;
				if (op == "out")
					m_RST_Row = 8;
				RST_Edit(0);
				return;
		}
		RST_Message("Unknown command");
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Sync()
	{
		if (m_sState == "saved" && m_sPath != m_RST_OpenedPath)
		{
			m_RST_OpenedPath = m_sPath;
			RST_Refresh(m_sPath);
			if (m_RST_Take && m_RST_Take.m_sPath == m_sPath)
				RST_Message("Take saved");
		}
		if (m_RST_Preview && m_RST_Take)
			m_RST_Take.m_iCursor = m_RST_Take.Nearest(m_RST_Preview.m_iTime + m_RST_Take.m_aTimes[m_RST_Take.m_iIn]);
	}

	//------------------------------------------------------------------------------------------------
	string Studio(string op, int value)
	{
		if (!m_RST_Hud)
			return "Studio unavailable";
		RST_Sync();
		if (op != "status" && op != "sources")
			RST_Action(op, value);
		RST_Sync();
		RST_Draw();
		string s = Status() + " takes=" + m_RST_Files.Count() + " panel=" + m_RST_Expanded + " row=" + m_RST_Row + " source=" + m_RST_Source;
		s += " available=" + RST_CanShow() + " bar=" + m_RST_Mini.IsVisible();
		s += " sources=" + RST_SourceCount();
		if (op == "sources")
		{
			s += " 0=vehicle 1=aimed 2=boulder 3=crate 4=copy";
			foreach (int i, RST_DropProp option : m_RST_Props)
				s += string.Format(" %1=%2", RST_FIRST_PROP + i, option.m_sModel);
			if (RST_SourceCount() > RST_FIRST_PROP + m_RST_Props.Count())
				s += string.Format(" %1=%2", RST_SourceCount() - 1, m_sTarget);
		}
		RST_DropProp prop = RST_Prop();
		if (prop)
			s += string.Format(" prop=%1 massKg=%2 shape=%3 heightM=%4 surface=%5", prop.m_sModel, prop.m_fMass, prop.Shape(), m_RST_Heights[m_RST_Height], prop.m_sSurface);
		RST_StudioTake t = m_RST_Take;
		if (t)
			s += string.Format(" selected=%1 inMs=%2 outMs=%3 frame=%4 ms=%5", t.m_sPath, t.m_aTimes[t.m_iIn], t.m_aTimes[t.m_iOut], t.m_iCursor, t.m_aTimes[t.m_iCursor]);
		if (m_RST_Preview)
		{
			s += " preview=" + m_RST_Preview.m_sState;
			RST_TimelineTrack track = m_RST_Preview.m_aTracks[0];
			s += " impactSounds=" + track.m_iImpactStarts + " impactFailures=" + track.m_iImpactFailures;
		}
		if (m_RST_Input)
		{
			array<string> keys = {};
			array<BaseContainer> filters = {};
			bool bound = m_RST_Input.GetActionKeybinding(RST_TOGGLE, keys, filters, EInputDeviceType.KEYBOARD);
			s += " hotkey=" + bound + " context=" + m_RST_Input.IsActionActive(RST_TOGGLE) + " presses=" + m_RST_Presses;
			s += " forward=" + m_RST_Input.IsActionActive("CharacterForward") + " look=" + m_RST_Input.IsActionActive("CharacterTurnRight");
			foreach (string key : keys)
				s += " " + key;
		}
		return s + " notice=" + m_RST_Notice;
	}

	//------------------------------------------------------------------------------------------------
	protected string RST_Seconds(int ms)
	{
		int s = ms / 1000;
		int fraction = ms % 1000;
		return s.ToString() + "." + (1000 + fraction).ToString().Substring(1, 3) + " s";
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Text(string name, string val)
	{
		TextWidget label = TextWidget.Cast(m_RST_Hud.FindAnyWidget(name));
		if (label && label.GetText() != val)
			label.SetText(val);
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Wire(string id)
	{
		Widget w = m_RST_Hud.FindAnyWidget("Btn" + id);
		if (!w)
			return;
		RST_StudioButton button = new RST_StudioButton();
		button.m_Owner = this;
		button.m_sId = id;
		w.AddHandler(button);
	}

	//------------------------------------------------------------------------------------------------
	//! Only gameplay, Game Master and our own dialog may use the recorder UI.
	protected bool RST_CanShow()
	{
		MenuManager menus = GetGame().GetMenuManager();
		if (!menus)
			return false;
		MenuBase top = menus.GetTopMenu();
		return !top || top == m_RST_Menu || top == menus.FindMenuByPreset(ChimeraMenuPreset.EditorMenu);
	}

	//------------------------------------------------------------------------------------------------
	void RST_Closed()
	{
		m_RST_Expanded = false;
		m_RST_Drag = null;
		m_RST_Menu = null;
		m_RST_Hud = m_RST_Mini;
		if (m_RST_Mini)
			m_RST_Mini.SetVisible(RST_CanShow());
		m_RST_Draw = 0;
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Panel()
	{
		if (m_RST_Menu)
		{
			GetGame().GetMenuManager().CloseMenu(m_RST_Menu);
			return;
		}
		if (!RST_CanShow())
			return;
		SCR_ConfigurableDialogUiProxy proxy = SCR_ConfigurableDialogUiProxy.Cast(GetGame().GetMenuManager().OpenDialog(ChimeraMenuPreset.ConfigurableDialog));
		if (!proxy)
		{
			RST_Message("Menu unavailable");
			return;
		}
		RST_StudioDialog dialog = new RST_StudioDialog();
		dialog.m_Owner = this;
		proxy.GetRootWidget().AddHandler(dialog);
		proxy.Init(dialog);
		proxy.SetActionContext("MenuContext");
		m_RST_Menu = proxy;
		Widget screen = GetGame().GetWorkspace().CreateWidgets("{C4A7CD5AE6FA1203}UI/layouts/RST_MotionStudio.layout", proxy.GetRootWidget());
		if (!screen)
		{
			GetGame().GetMenuManager().CloseMenu(proxy);
			return;
		}
		AlignableSlot.SetHorizontalAlign(screen, LayoutHorizontalAlign.Stretch);
		AlignableSlot.SetVerticalAlign(screen, LayoutVerticalAlign.Stretch);
		m_RST_Hud = screen;
		m_RST_Expanded = true;
		m_RST_Mini.SetVisible(false);
		screen.FindAnyWidget("Mini").SetVisible(false);
		screen.FindAnyWidget("Desk").SetVisible(true);
		array<string> ids = {"Close", "Record", "Latest", "Scrub", "Prev", "Play", "Stop", "Replay", "Next", "In", "Out", "Reset", "Save"};
		foreach (string id : ids)
			RST_Wire(id);
		for (int i = 0; i < 5; i++)
		{
			RST_Wire("L" + i);
			RST_Wire("R" + i);
		}
		RST_Draw();
	}

	//------------------------------------------------------------------------------------------------
	void RST_Scrub(Widget w, bool held)
	{
		m_RST_Drag = null;
		if (!m_RST_Take || !w || Busy())
			return;
		if (held)
			m_RST_Drag = w;
		int x, y;
		float left, top, width, height;
		w.GetScreenPos(left, top);
		w.GetScreenSize(width, height);
		WidgetManager.GetMousePos(x, y);
		if (width <= 0)
			return;
		RST_SeekFraction((x - left) / width);
	}

	//------------------------------------------------------------------------------------------------
	void RST_SeekFraction(float fraction)
	{
		if (!m_RST_Take || Busy())
			return;
		int end = m_RST_Take.m_aTimes[m_RST_Take.m_aTimes.Count() - 1];
		int at = Math.Round(Math.Clamp(fraction, 0, 1) * end);
		RST_Action("seek", at);
		m_RST_Draw = 0;
	}

	//------------------------------------------------------------------------------------------------
	void RST_Click(string id)
	{
		RST_Sync();
		if (id == "Open" || id == "Close")
			RST_Action("panel", 0);
		else if (id == "Finish")
		{
			if (m_sState == "recording")
				RST_Action("stop", 0);
		}
		else if (id == "Record")
			RST_Action("record", 0);
		else if (id == "Latest")
			RST_Action("latest", 0);
		else if (id == "Play")
			RST_Action("play", 0);
		else if (id == "Replay")
			RST_Action("replay", 0);
		else if (id == "Stop")
			RST_Action("stop", 0);
		else if (id == "Save")
			RST_Action("save", 0);
		else if (id == "Reset")
		{
			if (m_RST_Take && !Busy())
			{
				RST_Clear();
				m_RST_Take.m_iIn = 0;
				m_RST_Take.m_iOut = m_RST_Take.m_aTimes.Count() - 1;
				m_RST_Take.m_iCursor = 0;
				m_RST_HasOffset = false;
			}
		}
		else if (id == "In" || id == "Out")
		{
			m_RST_Row = 7;
			if (id == "Out")
				m_RST_Row = 8;
			RST_Action("apply", 0);
		}
		else
		{
			m_RST_Row = 6;
			if ((id.StartsWith("L") || id.StartsWith("R")) && id.Length() == 2)
				m_RST_Row = id.Substring(1, 1).ToInt();
			if (id.StartsWith("L") || id == "Prev")
				RST_Action("left", 0);
			else
				RST_Action("right", 0);
		}
		RST_Sync();
		RST_Draw();
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Enable(string id, bool enabled)
	{
		Widget button = m_RST_Hud.FindAnyWidget("Btn" + id);
		if (!button)
			return;
		button.SetEnabled(enabled);
		if (enabled)
			button.SetOpacity(1);
		else
			button.SetOpacity(0.38);
	}

	//------------------------------------------------------------------------------------------------
	protected string RST_Age(string file)
	{
		array<string> parts = {};
		file.Split("_", parts, false);
		if (parts.Count() < 4)
			return "";
		int elapsed = Math.Max(0, System.GetUnixTime() - parts[2].ToInt());
		if (elapsed < 60)
			return "Just now";
		if (elapsed < 3600)
			return (elapsed / 60).ToString() + " min ago";
		if (elapsed < 86400)
			return (elapsed / 3600).ToString() + " h ago";
		return (elapsed / 86400).ToString() + " d ago";
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Draw()
	{
		if (!m_RST_Hud)
			return;
		RST_StudioTake t = m_RST_Take;
		string source = "My vehicle";
		if (m_RST_Source == 1)
			source = "Aimed vehicle or prop";
		if (m_RST_Source == 2)
			source = "Drop boulder";
		if (m_RST_Source == 3)
			source = "Drop crate";
		if (m_RST_Source == RST_COPY)
			source = "Copy prop";
		if (m_RST_Source >= RST_FIRST_PROP)
			source = m_sTarget;
		RST_DropProp prop = RST_Prop();
		if (prop)
			source = prop.Label();
		string state = "Ready";
		if (prop && m_RST_Expanded)
			state = string.Format("Ready   /   %1 kg   /   %2", prop.m_fMass, prop.Shape());
		string time = "0.000 s";
		string record = "Start recording";
		string play = "Play";
		if (t)
			time = RST_Seconds(t.m_aTimes[t.m_iCursor]);
		if (m_RST_Preview)
		{
			state = "Paused";
			if (m_RST_Preview.m_sState == "playing")
			{
				state = "Playing";
				play = "Pause";
			}
			if (m_RST_Preview.m_sState == "finished")
			{
				state = "Finished";
				play = "Replay";
			}
		}
		if (m_RST_Source == RST_COPY)
			record = "Copy model at crosshair";
		else if (RST_DropMode())
			record = "Drop at crosshair and record";
		else if (m_RST_Source == 1)
			record = "Record object at crosshair";
		if (m_sState == "armed")
		{
			state = "Waiting for subject";
			if (m_sSelector == "@vehicle")
				state = "Waiting for vehicle";
			if (m_Subject && m_bWait)
				state = "Waiting for motion";
			time = "0.000 s";
			record = "Cancel waiting";
		}
		if (m_sState == "recording")
		{
			state = "Recording";
			if (!m_Subject)
				state = "Subject gone";
			else if (m_iParts > 0)
				state = "Recording part " + (m_iParts + 1);
			time = RST_Seconds(m_iLast);
			record = "Stop and save";
		}
		if (m_sState == "write_failed")
		{
			state = "Write failed";
			record = "Retry save";
		}
		if (m_sState == "too_short" && !m_RST_Preview)
			state = "Too short";
		if (GetOwner().GetWorld().GetWorldTime() > m_RST_Until)
			m_RST_Notice = "";
		if (!m_RST_Notice.IsEmpty())
			state = m_RST_Notice;
		if (!m_RST_Expanded)
		{
			m_RST_Hud.FindAnyWidget("BtnFinish").SetVisible(m_sState == "recording");
			m_RST_Hud.FindAnyWidget("MiniPad").SetVisible(m_sState == "recording");
			RST_Text("MiniTitle", state + "   " + time);
			return;
		}
		m_RST_Hud.FindAnyWidget("Sight").SetVisible(m_RST_Aimed || RST_DropMode() || m_RST_Source == 1);
		RST_Text("Status", state);
		RST_Text("Clock", time);
		RST_Text("TxtRecord", record);
		RST_Text("TxtPlay", play);
		RST_Text("Val0", source);
		RST_Text("Key1", "Start");
		if (RST_DropMode())
		{
			RST_Text("Key1", "Drop height");
			RST_Text("Val1", m_RST_Heights[m_RST_Height].ToString() + " m");
		}
		else if (m_RST_Move)
			RST_Text("Val1", "First motion");
		else
			RST_Text("Val1", "Immediately");
		if (m_RST_Limits[m_RST_Limit] == 0)
			RST_Text("Val2", "Until stopped");
		else
			RST_Text("Val2", m_RST_Limits[m_RST_Limit].ToString() + " s");
		if (m_RST_Aimed)
			RST_Text("Val4", "At crosshair");
		else
			RST_Text("Val4", "Original position");
		bool edit = !Busy();
		for (int i = 0; i < 5; i++)
		{
			bool available = edit && (i < 3 || t != null);
			RST_Enable("L" + i, available);
			RST_Enable("R" + i, available);
		}
		bool review = edit && t != null;
		RST_Enable("Latest", edit);
		RST_Enable("Play", review);
		RST_Enable("Stop", review && m_RST_Preview != null);
		RST_Enable("Replay", review);
		RST_Enable("Prev", review && t.m_iCursor > t.m_iIn);
		RST_Enable("Next", review && t.m_iCursor < t.m_iOut);
		RST_Enable("Scrub", review);
		RST_Enable("In", review && t.m_iCursor < t.m_iOut);
		RST_Enable("Out", review && t.m_iCursor > t.m_iIn);
		bool cut = t && (t.m_iIn > 0 || t.m_iOut < t.m_aTimes.Count() - 1);
		RST_Enable("Reset", review && cut);
		RST_Enable("Save", review && cut);
		if (!t)
		{
			RST_Text("File", "No recordings");
			RST_Text("Val3", "None");
			return;
		}
		int index = m_RST_Files.Count() - m_RST_Files.Find(t.m_sPath);
		RST_Text("File", index.ToString() + " of " + m_RST_Files.Count() + "     /     " + RST_Age(t.m_sPath));
		RST_Text("Val3", t.m_sLabel);
		int first = t.m_aTimes[t.m_iIn];
		int last = t.m_aTimes[t.m_iOut];
		int total = t.m_aTimes[t.m_aTimes.Count() - 1];
		int cursor = t.m_aTimes[t.m_iCursor];
		RST_Text("Frames", "Frame  " + (t.m_iCursor + 1).ToString() + " / " + t.m_aTimes.Count());
		RST_Text("Time", RST_Seconds(cursor) + "   /   " + RST_Seconds(total));
		RST_Text("TxtIn", "Set in   " + RST_Seconds(first));
		RST_Text("TxtOut", "Set out   " + RST_Seconds(last));
		string summary = "Saved";
		if (cut)
			summary = "Unsaved cut";
		RST_Text("Summary", summary + "     /     " + RST_Seconds(last - first) + "     /     " + (t.m_iOut - t.m_iIn + 1).ToString() + " frames");
		Widget span = m_RST_Hud.FindAnyWidget("Span");
		Widget thumb = m_RST_Hud.FindAnyWidget("Thumb");
		if (span && thumb && total > 0)
		{
			FrameSlot.SetPosX(span, 582.0 * first / total);
			FrameSlot.SetSizeX(span, 582.0 * (last - first) / total);
			FrameSlot.SetPosX(thumb, 575.0 * cursor / total);
		}
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Toggle()
	{
		if (!RST_CanShow())
			return;
		m_RST_Pending = true;
		m_RST_Presses++;
	}

	//------------------------------------------------------------------------------------------------
	protected void RST_Tick()
	{
		if (!m_RST_Hud)
			return;
		float now = GetOwner().GetWorld().GetWorldTime();
		bool available = RST_CanShow();
		if (!available)
		{
			m_RST_Pending = false;
			m_RST_Drag = null;
			if (m_RST_Menu)
				GetGame().GetMenuManager().CloseMenu(m_RST_Menu);
		}
		bool showBar = available && !m_RST_Expanded;
		if (m_RST_Mini.IsVisible() != showBar)
			m_RST_Mini.SetVisible(showBar);
		if (m_RST_Pending)
		{
			m_RST_Pending = false;
			RST_Panel();
			m_RST_Draw = 0;
		}
		if (now < m_RST_Draw)
			return;
		if (m_RST_Drag)
			RST_Scrub(m_RST_Drag, true);
		m_RST_Draw = now + 70;
		RST_Sync();
		if (available)
			RST_Draw();
	}
}
#endif
