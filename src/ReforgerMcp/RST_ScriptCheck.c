//! Only mounted in a disposable preview process. The candidate method is never called.
modded class ArmaReforgerScripted
{
	protected ref RST_ScriptCheckWorker m_RSTScriptCheckWorker;

	//------------------------------------------------------------------------------------------------
	override void OnAfterInit(BaseWorld world)
	{
		super.OnAfterInit(world);
		if (!System.IsCLIParam("RST_ScriptPreview"))
			return;

		m_RSTScriptCheckWorker = new RST_ScriptCheckWorker();
		GetCallqueue().CallLater(m_RSTScriptCheckWorker.FirstFrame, 1, false);
	}
}

class RST_ScriptCheckWorker : Managed
{
	protected int m_iSequence;

	//------------------------------------------------------------------------------------------------
	void FirstFrame()
	{
		GetGame().GetCallqueue().CallLater(CheckRequest, 1, true);
		Print("RST_ScriptCheck first frame");
	}

	//------------------------------------------------------------------------------------------------
	protected void CheckRequest()
	{
		string request = string.Format("$profile:request%1.txt", m_iSequence);
		if (!FileIO.FileExists(request))
			return;

		int sequence = m_iSequence++;
		ScriptModule child = ScriptModule.LoadScript(GetGame().GetScriptModule(), "$profile:Source");
		string state = "rejected";
		int received = -1;
		if (child)
		{
			state = "unverified";
			if (child.Call(null, "RST_ScriptCheckReceipt", false, received) && received == sequence)
				state = "accepted";

			delete child;
		}

		FileHandle output = FileIO.OpenFile(string.Format("$profile:reply%1.txt", sequence), FileMode.WRITE);
		if (!output)
			return;

		output.WriteLine(string.Format("%1 %2 %3", state, sequence, received));
		output.Close();
		FileHandle ready = FileIO.OpenFile(string.Format("$profile:done%1.txt", sequence), FileMode.WRITE);
		if (ready)
			ready.Close();
	}
}
