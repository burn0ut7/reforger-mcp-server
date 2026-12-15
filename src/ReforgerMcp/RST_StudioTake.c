#ifdef WORKBENCH
//! Read only recorder files from this profile. Preserve original frames on every cut.
class RST_StudioTake
{
	string m_sPath;
	string m_sLabel;
	ref array<string> m_aHeader = {};
	ref array<string> m_aRows = {};
	ref array<int> m_aTimes = {};
	ref array<ref RST_RecordedSeat> m_aSeats = {};
	int m_iIn;
	int m_iOut;
	int m_iCursor;

	//------------------------------------------------------------------------------------------------
	static string Label(string path)
	{
		array<string> parts = {};
		path.Split("/", parts, false);
		if (parts.IsEmpty())
			return "Object";
		string name = parts[parts.Count() - 1];
		name.Replace(".xob", "");
		name.Replace(".et", "");
		name.Replace("_", " ");
		if (name.Length() > 27)
			name = name.Substring(0, 27);
		return name;
	}

	//------------------------------------------------------------------------------------------------
	bool Load(string path)
	{
		if (!path.StartsWith("$profile:RST_Motion_") || !path.EndsWith(".txt") || path.Contains("/") || path.Contains("\\") || path.Contains(".."))
			return false;
		FileHandle f = FileIO.OpenFile(path, FileMode.READ);
		if (!f)
			return false;
		bool ok = Read(f);
		f.Close();
		if (ok)
			m_sPath = path;
		return ok;
	}

	//------------------------------------------------------------------------------------------------
	protected bool Read(FileHandle f)
	{
		string line;
		if (f.ReadLine(line) <= 0)
			return false;
		line.Split("|", m_aHeader, false);
		int n = m_aHeader.Count();
		if (n != 4 && n != 6 && n != 7)
			return false;
		bool impacts = m_aHeader[0] == "RST4";
		if ((n == 4 && m_aHeader[0] != "RST1") || (n == 6 && m_aHeader[0] != "RST2") || (n == 7 && m_aHeader[0] != "RST3" && !impacts))
			return false;
		int count = m_aHeader[3].ToInt();
		if (count < 2 || count > 72002 || m_aHeader[2].ToInt() < 1 || m_aHeader[2].ToInt() > 120)
			return false;
		m_sLabel = Label(m_aHeader[1]);
		int columns = 8;
		if (n > 4)
		{
			if (!m_aHeader[4].EndsWith(".et"))
				return false;
			m_sLabel = Label(m_aHeader[4]);
			columns = 16;
		}
		int last = -1;
		array<string> values = {};
		for (int i = 0; i < count; i++)
		{
			if (f.ReadLine(line) <= 0 || line.Length() > 512)
				return false;
			values.Clear();
			line.Split(" ", values, false);
			if (impacts)
			{
				if (values.Count() != 17 && values.Count() != 22)
					return false;
				if (values.Count() == 17 && values[16] != "0")
					return false;
				if (values.Count() == 22 && (values[16].ToInt() < 1 || values[16].ToInt() > 4 || values[18].ToInt() <= 0))
					return false;
			}
			else if (values.Count() != columns)
				return false;
			int ms = values[0].ToInt();
			if (ms.ToString() != values[0] || (i == 0 && ms != 0) || ms <= last || ms > 660000 || values[7].ToFloat() <= 0)
				return false;
			m_aRows.Insert(line);
			m_aTimes.Insert(ms);
			last = ms;
		}
		int riders;
		if (n == 7)
			riders = m_aHeader[6].ToInt();
		if (riders < 0 || riders > 128)
			return false;
		for (int j = 0; j < riders; j++)
		{
			if (f.ReadLine(line) <= 0)
				return false;
			values.Clear();
			line.Split("|", values, false);
			if (values.Count() != 6 || values[0] != "S" || !values[5].EndsWith(".et"))
				return false;
			RST_RecordedSeat seat = new RST_RecordedSeat();
			seat.m_sSeat = values[1];
			seat.m_iIndex = values[2].ToInt();
			seat.m_iFrom = values[3].ToInt();
			seat.m_iUntil = values[4].ToInt();
			seat.m_sPrefab = values[5];
			if (seat.m_iFrom < 0 || seat.m_iFrom > last || (seat.m_iUntil != -1 && (seat.m_iUntil <= seat.m_iFrom || seat.m_iUntil > last)))
				return false;
			m_aSeats.Insert(seat);
		}
		m_iOut = count - 1;
		return f.ReadLine(line) <= 0;
	}

	//------------------------------------------------------------------------------------------------
	int Nearest(int ms)
	{
		int lo = 0;
		int hi = m_aTimes.Count() - 1;
		while (lo < hi)
		{
			int mid = (lo + hi) / 2;
			if (m_aTimes[mid] < ms)
				lo = mid + 1;
			else
				hi = mid;
		}
		if (lo > 0 && ms - m_aTimes[lo - 1] < m_aTimes[lo] - ms)
			return lo - 1;
		return lo;
	}

	//------------------------------------------------------------------------------------------------
	void CutSeats(notnull array<ref RST_RecordedSeat> seats)
	{
		int start = m_aTimes[m_iIn];
		int end = m_aTimes[m_iOut];
		foreach (RST_RecordedSeat source : m_aSeats)
		{
			if (source.m_iFrom > end || (source.m_iUntil >= 0 && source.m_iUntil <= start))
				continue;
			RST_RecordedSeat seat = new RST_RecordedSeat();
			seat.m_sSeat = source.m_sSeat;
			seat.m_iIndex = source.m_iIndex;
			seat.m_sPrefab = source.m_sPrefab;
			seat.m_iFrom = Math.Max(0, source.m_iFrom - start);
			if (source.m_iUntil >= 0 && source.m_iUntil <= end)
				seat.m_iUntil = source.m_iUntil - start;
			seats.Insert(seat);
		}
	}

	//------------------------------------------------------------------------------------------------
	string SaveCopy()
	{
		array<ref RST_RecordedSeat> seats = {};
		CutSeats(seats);
		string stem = "$profile:RST_Motion_" + System.GetUnixTime().ToString() + "_";
		int i;
		while (FileIO.FileExists(stem + i.ToString() + ".txt"))
			i++;
		string path = stem + i.ToString() + ".txt";
		FileHandle file = FileIO.OpenFile(path, FileMode.WRITE);
		if (!file)
			return "";
		string header = m_aHeader[0] + "|" + m_aHeader[1] + "|" + m_aHeader[2] + "|" + (m_iOut - m_iIn + 1).ToString();
		if (m_aHeader.Count() > 4)
			header += "|" + m_aHeader[4] + "|" + m_aHeader[5];
		if (m_aHeader.Count() == 7)
			header += "|" + seats.Count().ToString();
		file.WriteLine(header);
		for (int j = m_iIn; j <= m_iOut; j++)
		{
			string row = m_aRows[j];
			int space = row.IndexOf(" ");
			file.WriteLine((m_aTimes[j] - m_aTimes[m_iIn]).ToString() + row.Substring(space, row.Length() - space));
		}
		foreach (RST_RecordedSeat seat : seats)
			file.WriteLine(seat.Encode());
		file.Close();
		return path;
	}

	//------------------------------------------------------------------------------------------------
	RST_TimelinePlayer Build()
	{
		RST_TimelinePlayer player = new RST_TimelinePlayer();
		RST_TimelineTrack track = new RST_TimelineTrack();
		track.m_sTarget = "Recorded";
		if (m_aHeader.Count() > 4)
		{
			track.m_Vehicle = new RST_TimelineVehicle();
			track.m_Vehicle.m_sPrefab = m_aHeader[4];
			array<ref RST_RecordedSeat> seats = {};
			CutSeats(seats);
			foreach (RST_RecordedSeat s : seats)
			{
				RST_TimelineRider r = new RST_TimelineRider();
				r.m_sSeat = s.m_sSeat;
				r.m_iIndex = s.m_iIndex;
				r.m_iFrom = s.m_iFrom;
				r.m_iUntil = s.m_iUntil;
				r.m_sCharacter = s.m_sPrefab;
				track.m_Vehicle.m_aCrew.Insert(r);
			}
		}
		else if (m_aHeader[1].EndsWith(".xob"))
			track.m_sMesh = m_aHeader[1];
		else
			return null;

		array<string> a = {};
		vector previous;
		for (int i = m_iIn; i <= m_iOut; i++)
		{
			a.Clear();
			m_aRows[i].Split(" ", a, false);
			RST_TimelineKey key = new RST_TimelineKey();
			key.m_iTime = m_aTimes[i] - m_aTimes[m_iIn];
			key.m_sEase = "linear";
			key.m_vPosition = Vector(a[1].ToFloat(), a[2].ToFloat(), a[3].ToFloat());
			vector angles = Vector(a[4].ToFloat(), a[5].ToFloat(), a[6].ToFloat());
			if (i > m_iIn)
			{
				vector other = Vector(angles[0] + 180, 180 - angles[1], angles[2] + 180);
				for (int k = 0; k < 3; k++)
				{
					angles[k] = angles[k] + 360 * Math.Round((previous[k] - angles[k]) / 360);
					other[k] = other[k] + 360 * Math.Round((previous[k] - other[k]) / 360);
				}
				if (vector.DistanceSq(previous, other) < vector.DistanceSq(previous, angles))
					angles = other;
			}
			previous = angles;
			key.m_vRotation = angles;
			key.m_fScale = a[7].ToFloat();
			if (a.Count() >= 16)
			{
				key.m_aDrive = {};
				for (int channel = 8; channel < a.Count(); channel++)
					key.m_aDrive.Insert(a[channel].ToInt());
			}
			track.m_aKeys.Insert(key);
		}
		player.m_iDuration = m_aTimes[m_iOut] - m_aTimes[m_iIn];
		player.m_aTracks.Insert(track);
		return player;
	}
}
#endif
