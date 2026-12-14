#ifdef WORKBENCH
class RST_StudioDialog : SCR_ConfigurableDialogUi
{
	RST_MotionRecorderComponent m_Owner;

	//------------------------------------------------------------------------------------------------
	override void OnMenuClose()
	{
		if (m_Owner)
			m_Owner.RST_Closed();
	}
}

class RST_StudioButton : ScriptedWidgetEventHandler
{
	RST_MotionRecorderComponent m_Owner;
	string m_sId;
	protected bool m_bPressed;

	//------------------------------------------------------------------------------------------------
	protected void Tint(Widget w, int color)
	{
		Widget bg = w.FindAnyWidget("Bg" + m_sId);
		if (bg)
			bg.SetColor(Color.FromInt(color));
	}

	//------------------------------------------------------------------------------------------------
	override bool OnMouseEnter(Widget w, int x, int y)
	{
		Tint(w, 0x44FFFFFF);
		return true;
	}

	//------------------------------------------------------------------------------------------------
	override bool OnMouseLeave(Widget w, Widget enterW, int x, int y)
	{
		Tint(w, 0x1CFFFFFF);
		return true;
	}

	//------------------------------------------------------------------------------------------------
	override bool OnMouseButtonDown(Widget w, int x, int y, int button)
	{
		if (!m_Owner || button != 0)
			return false;
		m_bPressed = true;
		Tint(w, 0x88EDC252);
		if (m_sId == "Scrub")
			m_Owner.RST_Scrub(w, true);
		return true;
	}

	//------------------------------------------------------------------------------------------------
	override bool OnMouseButtonUp(Widget w, int x, int y, int button)
	{
		if (!m_Owner || !m_bPressed || button != 0)
			return false;
		m_bPressed = false;
		Tint(w, 0x1CFFFFFF);
		if (m_sId == "Scrub")
			m_Owner.RST_Scrub(w, false);
		else
		{
			float left, top, width, height;
			w.GetScreenPos(left, top);
			w.GetScreenSize(width, height);
			int mx, my;
			WidgetManager.GetMousePos(mx, my);
			if (mx >= left && mx < left + width && my >= top && my < top + height)
				m_Owner.RST_Click(m_sId);
		}
		return true;
	}
}
#endif
