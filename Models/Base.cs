using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal sealed class Base
{
	// UI decoupling events — the WPF layer subscribes to these.
	public static event Action<string, string>? OnMessage;
	public static event Action<List<int>>? OnResultsChanged;
	public static event Action<int>? OnProgressChanged;
	public static event Func<Process[], Process?>? OnChooseProcess;

	public static void RaiseResultsChanged(List<int> results) => OnResultsChanged?.Invoke(results);
	public static void RaiseMessage(string message, string title) => OnMessage?.Invoke(message, title);

	public enum Genus : byte
	{
		None,
		Item,
		Hero,
		Misc,
		Location,
		Tower
	}

	public delegate void GenericDG();

	public static bool FullScan;

	public static bool PauseScan;

	public static bool SimulateG;

	public static bool Renew = true;

	public static int RenewTime = 5000;

	public static DateTime RenewDate;

	public static int FreezeTime = 5;

	public static DateTime FreezeDate;

	public static int SimulateTime = 1000;

	public static DateTime SimulateDate;

	public static List<int> ItemResults = new List<int>();

	public static List<int> HeroResults = new List<int>();

	public static List<int> MiscResults = new List<int>();

	public static List<int> LocationResults = new List<int>();

	public static List<int> TowerResults = new List<int>();

	public static List<bool> MiscFloatTracks = new List<bool>();

	public static List<float> LocationValues = new List<float>();

	public static Dictionary<int, int> MiscFreeze = new Dictionary<int, int>();

	public static Dictionary<int, float> LocationFreeze = new Dictionary<int, float>();

	public static byte[] Search = Array.Empty<byte>();

	public static byte[] Mask = Array.Empty<byte>();

	public static LinearColorNative[] ColorTable1 = Array.Empty<LinearColorNative>();

	public static LinearColorNative[] ColorTable2 = Array.Empty<LinearColorNative>();

	public static Scanner Instance = new Scanner(ProgressChange);

	private static MemoryStream MaskStream = null!;

	private static BinaryWriter MaskWriter = null!;

	private static readonly UnicodeEncoding Unicode = new UnicodeEncoding();

	// %LOCALAPPDATA%\Modinator\modinator_log.txt — beside overrides.json /
	// hotkeys.json / prefs.json. It used to sit next to the exe, which is
	// unwritable when the tool is run from Program Files (logging then
	// silently no-op'd into the empty catch below) and hard to describe to
	// someone who downloaded the exe to an arbitrary folder. Debug builds
	// are the diagnostic artifact we ask remote users for, so the log has to
	// land somewhere predictable and always-writable. Surfaced in the
	// Settings diagnostic report and by Settings → OPEN FOLDER.
	public static readonly string LogPath = System.IO.Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		"Modinator", "modinator_log.txt");

	// The session before this one. BeginSession moves the current log here
	// at startup instead of discarding it, so a user who restarts the tool
	// after hitting a bug (the natural thing to do) still has that session.
	// One generation only: two obvious files, never a folder to dig through.
	public static readonly string PrevLogPath = System.IO.Path.Combine(
		System.IO.Path.GetDirectoryName(LogPath)!, "modinator_log.prev.txt");

	// ONE SESSION PER FILE (plus the one previous, above). A user who sends
	// their log sends exactly the run that went wrong — not months of
	// accumulated noise. The cap only guards against a runaway loop filling
	// the disk mid-session.
	private const long LogCapBytes = 5L * 1024 * 1024;
	private static readonly object LogLock = new();
	private static bool _logCapped;

	// Last line of every session that closed normally. Its absence from the
	// previous log means that session crashed or was killed — reported at
	// the top of the next one and in COPY REPORT.
	private const string SessionEndMarker = "=== session ended cleanly ===";

	// Previous session's outcome, set by BeginSession: true = ended cleanly,
	// false = crashed / killed, null = no previous log (or one from an
	// older build that didn't write the marker).
	public static bool? PreviousSessionEndedCleanly { get; private set; }

	// LOGGING NEVER READS GAME MEMORY. Everything below comes from the OS,
	// the game's exe file on disk and the tool's own state, so the log keeps
	// working exactly when memory reads are what broke.

	// Verbose per-tick diagnostics — STILL Debug-only, deliberately. These
	// fire from the Auto-Kill loop and the scan paths; writing them every tick
	// in a shipped build costs real file I/O under a lock for no user benefit.
	[System.Diagnostics.Conditional("DEBUG")]
	public static void Log(string message) => WriteLog(message);

	// Events worth having when something goes wrong: attach failures, scan
	// outcomes, discovery results, crashes. ALWAYS compiled — this is the log
	// users are asked to share, so it has to exist in the Release build.
	public static void LogEvent(string message) => WriteLog(message);

	// Start a fresh session log, keeping the previous run's as PrevLogPath.
	public static void BeginSession(string header)
	{
		lock (LogLock)
		{
			_logCapped = false;
			try
			{
				System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
				PreviousSessionEndedCleanly = null;
				if (System.IO.File.Exists(LogPath))
				{
					PreviousSessionEndedCleanly = EndedCleanly(LogPath);
					System.IO.File.Move(LogPath, PrevLogPath, overwrite: true);
				}
				if (PreviousSessionEndedCleanly == false)
					header += "\n(previous session did not end cleanly — crashed or was force-closed; see modinator_log.prev.txt)";
				System.IO.File.WriteAllText(LogPath, header + "\n");
				// A rotated file left by an older build would otherwise sit
				// there forever — and it is exactly the one a confused user
				// attaches instead of the current session.
				string stale = LogPath + ".1";
				if (System.IO.File.Exists(stale)) System.IO.File.Delete(stale);
			}
			catch { }
		}
	}

	// Last line of a normal shutdown (App.OnExit). Written even with the
	// log switched off or capped, like the header — it is a marker, not
	// content.
	public static void EndSession()
	{
		lock (LogLock)
		{
			try { System.IO.File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {SessionEndMarker}\n"); }
			catch { }
		}
	}

	// null when the log predates the marker: an older build's log has no
	// marker even when it shut down normally, so absence proves nothing.
	private static bool? EndedCleanly(string path)
	{
		try
		{
			string first;
			using (var r = new System.IO.StreamReader(path)) first = r.ReadLine() ?? "";
			if (!first.Contains("| admin ")) return null;
			using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
			long start = Math.Max(0, fs.Length - 512);
			fs.Seek(start, System.IO.SeekOrigin.Begin);
			byte[] tail = new byte[fs.Length - start];
			int read = fs.Read(tail, 0, tail.Length);
			return Encoding.UTF8.GetString(tail, 0, read).Contains(SessionEndMarker);
		}
		catch { return null; }
	}

	// One block per game process: where the exe is, its version, and
	// whether it is the same build as last time — the line that answers
	// "did a patch break it". Read from the exe FILE (never game memory),
	// once per pid, from both attach paths (Base.OpenProcess and the
	// Auto-Kill handle). The game-closed line comes from the OS's process
	// exit notification, so it costs nothing and needs no polling.
	private static int _loggedGamePid;
	private static Process? _watchedGame;

	public static void LogGameAttach(int pid)
	{
		try
		{
			if (pid == 0) return;
			lock (LogLock)
			{
				if (pid == _loggedGamePid) return;
				_loggedGamePid = pid;
			}
			string path = "";
			try { using var p = Process.GetProcessById(pid); path = p.MainModule?.FileName ?? ""; } catch { }
			if (path.Length == 0) path = ImagePathOf(pid); // MainModule can fail across bitness (ARM64 build)
			if (path.Length > 0) Modinator.UpkIconStore.HintGameExePath(path);
			var sb = new StringBuilder($"Game attached: DunDefGame pid {pid}");
			if (path.Length == 0) sb.Append(" — exe path unavailable");
			else
			{
				sb.Append("\n    exe     : " + path);
				try
				{
					var fi = new System.IO.FileInfo(path);
					var vi = FileVersionInfo.GetVersionInfo(path);
					sb.Append($"\n    file    : {fi.Length:N0} bytes, modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}, " +
							  $"version {(string.IsNullOrWhiteSpace(vi.FileVersion) ? "(none)" : vi.FileVersion)}");
				}
				catch { }
				uint stamp = ReadPeStampFromFile(path);
				if (stamp != 0)
				{
					string build = $"0x{stamp:X8} ({DateTimeOffset.FromUnixTimeSeconds(stamp).UtcDateTime:yyyy-MM-dd})";
					var prefs = Modinator.Prefs.Current;
					bool is64 = Instance.TargetIs64Bit;
					string? last = is64 ? prefs.LastGameBuild64 : prefs.LastGameBuild;
					string verdict = string.IsNullOrEmpty(last) ? "first time seen"
								   : last == build ? "same build as last time"
								   : "NEW GAME BUILD — last seen " + last;
					sb.Append($"\n    build   : {build} — {verdict}");
					if (last != build)
					{
						if (is64) prefs.LastGameBuild64 = build;
						else prefs.LastGameBuild = build;
						prefs.Save();
					}
				}
			}
			LogEvent(sb.ToString());

			try
			{
				var watch = Process.GetProcessById(pid);
				watch.EnableRaisingEvents = true;
				watch.Exited += (_, _) => LogEvent($"Game closed: DunDefGame pid {pid} exited");
				var old = System.Threading.Interlocked.Exchange(ref _watchedGame, watch);
				try { old?.Dispose(); } catch { }
			}
			catch { }
		}
		catch { }
	}

	// Named apart from Base.OpenProcess (the attach) so the two can't be confused.
	[DllImport("kernel32", EntryPoint = "OpenProcess", SetLastError = true)]
	private static extern IntPtr OpenProcessForQuery(uint access, bool inherit, int pid);
	[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
	[DllImport("kernel32")]
	private static extern bool CloseHandle(IntPtr handle);

	// Exe path via PROCESS_QUERY_LIMITED_INFORMATION — no memory access.
	private static string ImagePathOf(int pid)
	{
		IntPtr h = IntPtr.Zero;
		try
		{
			h = OpenProcessForQuery(0x1000, false, pid);
			if (h == IntPtr.Zero) return "";
			var sb = new StringBuilder(1024);
			int size = sb.Capacity;
			return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : "";
		}
		catch { return ""; }
		finally { if (h != IntPtr.Zero) CloseHandle(h); }
	}

	// PE COFF TimeDateStamp from the exe on disk — the same value the
	// Auto-Kill path reads out of the loaded module, without touching the
	// process.
	private static uint ReadPeStampFromFile(string path)
	{
		try
		{
			using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
			using var br = new System.IO.BinaryReader(fs);
			if (br.ReadUInt16() != 0x5A4D) return 0; // "MZ"
			fs.Seek(0x3C, System.IO.SeekOrigin.Begin);
			int e_lfanew = br.ReadInt32();
			if (e_lfanew <= 0 || e_lfanew > 0x10000) return 0;
			fs.Seek(e_lfanew, System.IO.SeekOrigin.Begin);
			if (br.ReadUInt32() != 0x00004550u) return 0; // "PE\0\0"
			fs.Seek(e_lfanew + 8, System.IO.SeekOrigin.Begin);
			return br.ReadUInt32();
		}
		catch { return 0; }
	}

	private static void WriteLog(string message)
	{
		if (!Modinator.Prefs.Current.ErrorLogEnabled) return;
		try
		{
			lock (LogLock)
			{
				if (_logCapped) return;
				System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
				if (System.IO.File.Exists(LogPath)
					&& new System.IO.FileInfo(LogPath).Length > LogCapBytes)
				{
					_logCapped = true;
					System.IO.File.AppendAllText(LogPath,
						"[log reached 5 MB — further lines dropped for this session]\n");
					return;
				}
				System.IO.File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n");
			}
		}
		catch { }
	}

	public static IntPtr MainWindow;

	private static Process? LastProcess;

	// PID the Scanner is currently attached to (0 = none / exited). Lets
	// the Auto-Kill handle path target the SAME game instance the user
	// picked in the choose-process dialog instead of "first process found"
	// — with two DunDefGame instances the two paths could otherwise read
	// different processes.
	public static int AttachedPid
	{
		get
		{
			try
			{
				var p = LastProcess;
				if (p != null && Instance.Handle != IntPtr.Zero && !p.HasExited) return p.Id;
			}
			catch { }
			return 0;
		}
	}

	// Throttles the (process-enumerating) attachment re-validation in
	// OpenProcess so callers on the 50 ms timer aren't slowed every tick.
	private static DateTime _lastAttachVerify = DateTime.MinValue;

	public static void RunFirstScan(int index, int step, GenericDG fail, GenericDG success, ref List<int> results)
	{
		try
		{
			if (PauseScan)
			{
				Instance.Suspend();
			}
			Instance.ScanPages();
			if (FullScan)
			{
				Instance.FirstScan(Search, 0, 4, Mask);
			}
			else
			{
				Instance.FirstScan(Search, index, step, Mask);
			}
			results = new List<int>(Instance.Results);
		}
		catch (FormatException)
		{
			fail();
			OnMessage?.Invoke("Did you set at least one value to search for?", "Error");
			return;
		}
		finally
		{
			if (PauseScan)
			{
				Instance.Resume();
			}
		}
		if (Instance.Results.Length == 0)
		{
			fail();
			OnMessage?.Invoke("Unable to find what you're searching for.", "Notice");
		}
		else
		{
			success();
		}
	}

	public static void RunNextScan(GenericDG fail, GenericDG success, ref List<int> results)
	{
		if (results.Count == 0)
		{
			fail();
			OnMessage?.Invoke("Unable to find what you're searching for.", "Notice");
			return;
		}
		try
		{
			if (PauseScan)
			{
				Instance.Suspend();
			}
			Instance.NextScan(Search, Mask);
		}
		catch (FormatException)
		{
			fail();
			OnMessage?.Invoke("Did you set at least one value to search for?", "Error");
			return;
		}
		finally
		{
			if (PauseScan)
			{
				Instance.Resume();
			}
		}
		results = new List<int>(Instance.Results);
		success();
		if (Instance.Results.Length == 0)
		{
			fail();
			OnMessage?.Invoke("Unable to find what you're searching for.", "Notice");
		}
	}

	public static string GetDescription(int address, Genus type, bool isFloat)
	{
		string result;
		try
		{
			switch (type)
			{
			case Genus.Item:
			{
				Log($"GetDescription: Item at 0x{address:X8}");
				try
				{
					result = ReadUni<ItemNative>(address, "Description");
					Log($"GetDescription: Description='{result}'");
					if (string.IsNullOrWhiteSpace(result))
					{
						// No flavor text: fall back to the item's display name
						// (custom → rolled base name → archetype), the same
						// resolver the Forge cards use.
						result = Modinator.ItemNames.DisplayName(unchecked(address - 0x38));
						Log($"GetDescription: DisplayName='{result}'");
					}
				}
				catch (Exception ex)
				{
					Log($"GetDescription: ReadUni threw {ex.GetType().Name}: {ex.Message}");
					result = string.Empty;
				}
				break;
			}
			case Genus.Hero:
				result = ReadUni<HeroNative>(address, "HeroName");
				break;
			case Genus.Misc:
			{
				byte[] value5 = Instance.ReadMemory(address, 4);
				result = ((!isFloat) ? BitConverter.ToInt32(value5, 0).ToString("N0") : BitConverter.ToSingle(value5, 0).ToString("N2"));
				break;
			}
			case Genus.Location:
			{
				byte[] value = Instance.ReadMemory(address, 12);
				float value2 = BitConverter.ToSingle(value, 0);
				float value3 = BitConverter.ToSingle(value, 4);
				float value4 = BitConverter.ToSingle(value, 8);
				result = ValidCoord(value2) && ValidCoord(value3) && ValidCoord(value4)
					? string.Format("X: {0}, Y: {1}, Z: {2}", value2.ToString("N0"), value3.ToString("N0"), value4.ToString("N0"))
					: string.Empty;
				break;
			}
			case Genus.Tower:
			{
				byte[] towerHp = Instance.ReadMemory(address, 8);
				int cur = BitConverter.ToInt32(towerHp, 0);
				int max = BitConverter.ToInt32(towerHp, 4);
				result = string.Format("HP: {0}/{1}", cur.ToString("N0"), max.ToString("N0"));
				break;
			}
			default:
				result = string.Empty;
				break;
			}
		}
		catch (Exception)
		{
			result = string.Empty;
		}
		return result;
	}

	public static string Truncate(string name)
	{
		if (name.Length > 20)
		{
			return name.Remove(19) + "...";
		}
		return name;
	}

	private static bool ValidCoord(float value)
	{
		if (!(value <= 200000f) || !(value >= -200000f))
		{
			return false;
		}
		return true;
	}

	public static void HandleManaFreeze(int address, bool freeze)
	{
		if (freeze)
		{
			byte[] value = Instance.ReadMemory(address, 4);
			int value2 = BitConverter.ToInt32(value, 0);
			if (MiscFreeze.ContainsKey(address))
			{
				MiscFreeze[address] = value2;
			}
			else
			{
				MiscFreeze.Add(address, value2);
			}
		}
		else if (MiscFreeze.ContainsKey(address))
		{
			MiscFreeze.Remove(address);
		}
	}

	public static void PasteClone(int address, ItemNative cloneTo, ItemNative cloneFrom)
	{
		cloneFrom.EquipmentID1 = cloneTo.EquipmentID1;
		cloneFrom.EquipmentID2 = cloneTo.EquipmentID2;
		byte[] data = Push(cloneFrom);
		Instance.WriteMemory(address, data);
	}

	public static void HandleLocationFreeze(int address, bool freeze)
	{
		if (freeze)
		{
			byte[] value = Instance.ReadMemory(address + 8, 4);
			float value2 = BitConverter.ToSingle(value, 0);
			if (LocationFreeze.ContainsKey(address))
			{
				LocationFreeze[address] = value2;
			}
			else
			{
				LocationFreeze.Add(address, value2);
			}
		}
		else if (LocationFreeze.ContainsKey(address))
		{
			LocationFreeze.Remove(address);
		}
	}

	public static void ShowMainResults(ref List<int> results)
	{
		OnResultsChanged?.Invoke(results);
	}

	public static void ProgressChange(int value)
	{
		OnProgressChanged?.Invoke(value);
	}

	public static ItemNative ItemToNative(ItemSearch s)
	{
		ItemNative result = new ItemNative
		{
			StatModifiers = new int[10]
		};
		result.StatModifiers[0] = s.HeroHealth;
		result.StatModifiers[1] = s.HeroSpeed;
		result.StatModifiers[2] = s.HeroDamage;
		result.StatModifiers[3] = s.HeroCasting;
		result.StatModifiers[4] = s.HeroSkill1;
		result.StatModifiers[5] = s.HeroSkill2;
		result.StatModifiers[6] = s.TowerHealth;
		result.StatModifiers[7] = s.TowerSpeed;
		result.StatModifiers[8] = s.TowerDamage;
		result.StatModifiers[9] = s.TowerRange;
		result.DamageReductions = new DamageNative[4];
		result.DamageReductions[0].Value = s.Generic;
		result.DamageReductions[1].Value = s.Poison;
		result.DamageReductions[2].Value = s.Fire;
		result.DamageReductions[3].Value = s.Lightning;
		result.WeaponKnockbackBonus = s.Knockback;
		result.WeaponChargeSpeedBonus = s.ChargeSpeed;
		result.WeaponNumberOfProjectilesBonus = s.NumberOfProjectiles;
		result.WeaponSpeedOfProjectilesBonus = s.SpeedOfProjectiles;
		result.WeaponReloadSpeedBonus = s.ReloadSpeed;
		result.EquipmentType = s.EquipmentType;
		result.Level = s.Level;
		result.MaxEquipmentLevel = s.MaxLevel;
		if (!string.IsNullOrEmpty(s.Description))
		{
			ref NativeArray description = ref result.Description;
			description = new NativeArray(s.Description.Length + 1);
		}
		return result;
	}

	public static ItemNative ItemToNative(ItemUser s)
	{
		ItemNative result = new ItemNative
		{
			StatModifiers = new int[10]
		};
		result.StatModifiers[0] = s.HeroHealth;
		result.StatModifiers[1] = s.HeroSpeed;
		result.StatModifiers[2] = s.HeroDamage;
		result.StatModifiers[3] = s.HeroCasting;
		result.StatModifiers[4] = s.HeroSkill1;
		result.StatModifiers[5] = s.HeroSkill2;
		result.StatModifiers[6] = s.TowerHealth;
		result.StatModifiers[7] = s.TowerSpeed;
		result.StatModifiers[8] = s.TowerDamage;
		result.StatModifiers[9] = s.TowerRange;
		result.DamageReductions = new DamageNative[4];
		ref DamageNative reference = ref result.DamageReductions[0];
		reference = DamageToNative(s.Generic);
		ref DamageNative reference2 = ref result.DamageReductions[1];
		reference2 = DamageToNative(s.Poison);
		ref DamageNative reference3 = ref result.DamageReductions[2];
		reference3 = DamageToNative(s.Fire);
		ref DamageNative reference4 = ref result.DamageReductions[3];
		reference4 = DamageToNative(s.Lightning);
		result.WeaponDamageBonus = s.Damage;
		result.WeaponNumberOfProjectilesBonus = s.NumberOfProjectiles;
		result.WeaponSpeedOfProjectilesBonus = s.SpeedOfProjectiles;
		result.WeaponAdditionalDamage = DamageToNative(s.ElementalDamage);
		result.WeaponDrawScaleMultiplier = s.DrawScale;
		result.WeaponSwingSpeedMultiplier = s.SwingSpeed;
		result.WeaponReloadSpeedBonus = s.ReloadSpeed;
		result.WeaponKnockbackBonus = s.Knockback;
		result.WeaponAltDamageBonus = s.RangedDamage;
		result.WeaponBlockingBonus = s.Blocking;
		result.WeaponClipAmmoBonus = s.ClipAmmo;
		result.WeaponChargeSpeedBonus = s.ChargeSpeed;
		result.WeaponShotsPerSecondBonus = s.ShotsPerSecond;
		result.NameIndex_Base = s.Quality1;
		result.NameIndex_QualityDescriptor = s.Quality2;
		result.NameIndex_DamageReduction = s.Quality3;
		result.Mystery = s.QualityFlag;
		result.ManualLR = s.LevelRequirement;
		result.PrimaryColorSet = IndexOfColor(ColorTable1, s.Color1);
		result.SecondaryColorSet = IndexOfColor(ColorTable2, s.Color2);
		result.PrimaryColorOverride = LinearColorToNative(s.Color1Override);
		result.SecondaryColorOverride = LinearColorToNative(s.Color2Override);
		result.MaximumSellWorth = s.MaximumValue;
		result.MinimumSellWorth = s.MinimumValue;
		result.MaxEquipmentLevel = s.MaxLevel;
		result.Level = s.Level;
		result.StoredMana = s.StoredMana;
		result.EquipmentID1 = s.ID1;
		result.EquipmentID2 = s.ID2;
		result.MyRating = s.Rating;
		result.MyRatingPercent = s.RatingPercent;
		result.EquipmentType = s.EquipmentType;
		int.TryParse(s.EquipmentTemplate, NumberStyles.HexNumber, null, out var result2);
		result.EquipmentTemplate = result2;
		return result;
	}

	public static ItemUser ItemToUser(ItemNative n)
	{
		ItemUser itemUser = new ItemUser();
		itemUser.HeroHealth = n.StatModifiers[0];
		itemUser.HeroSpeed = n.StatModifiers[1];
		itemUser.HeroDamage = n.StatModifiers[2];
		itemUser.HeroCasting = n.StatModifiers[3];
		itemUser.HeroSkill1 = n.StatModifiers[4];
		itemUser.HeroSkill2 = n.StatModifiers[5];
		itemUser.TowerHealth = n.StatModifiers[6];
		itemUser.TowerSpeed = n.StatModifiers[7];
		itemUser.TowerDamage = n.StatModifiers[8];
		itemUser.TowerRange = n.StatModifiers[9];
		itemUser.Generic = new DamageUser(resist: true, n.DamageReductions[0]);
		itemUser.Poison = new DamageUser(resist: true, n.DamageReductions[1]);
		itemUser.Fire = new DamageUser(resist: true, n.DamageReductions[2]);
		itemUser.Lightning = new DamageUser(resist: true, n.DamageReductions[3]);
		itemUser.Damage = n.WeaponDamageBonus;
		itemUser.RangedDamage = n.WeaponAltDamageBonus;
		itemUser.ElementalDamage = new DamageUser(resist: false, n.WeaponAdditionalDamage);
		itemUser.Blocking = n.WeaponBlockingBonus;
		itemUser.Knockback = n.WeaponKnockbackBonus;
		itemUser.ChargeSpeed = n.WeaponChargeSpeedBonus;
		itemUser.ShotsPerSecond = n.WeaponShotsPerSecondBonus;
		itemUser.NumberOfProjectiles = n.WeaponNumberOfProjectilesBonus;
		itemUser.SpeedOfProjectiles = n.WeaponSpeedOfProjectilesBonus;
		itemUser.ClipAmmo = n.WeaponClipAmmoBonus;
		itemUser.ReloadSpeed = n.WeaponReloadSpeedBonus;
		itemUser.Quality1 = n.NameIndex_Base;
		itemUser.Quality2 = n.NameIndex_QualityDescriptor;
		itemUser.Quality3 = n.NameIndex_DamageReduction;
		itemUser.QualityFlag = n.Mystery;
		itemUser.LevelRequirement = n.ManualLR;
		itemUser.Color1Override = LinearColorToUser(n.PrimaryColorOverride);
		itemUser.Color2Override = LinearColorToUser(n.SecondaryColorOverride);
		itemUser.DrawScale = n.WeaponDrawScaleMultiplier;
		itemUser.SwingSpeed = n.WeaponSwingSpeedMultiplier;
		itemUser.ID1 = n.EquipmentID1;
		itemUser.ID2 = n.EquipmentID2;
		itemUser.Rating = n.MyRating;
		itemUser.RatingPercent = n.MyRatingPercent;
		itemUser.EquipmentType = n.EquipmentType;
		itemUser.EquipmentTemplate = n.EquipmentTemplate.ToString("X");
		itemUser.MaximumValue = n.MaximumSellWorth;
		itemUser.MinimumValue = n.MinimumSellWorth;
		itemUser.Level = n.Level;
		itemUser.MaxLevel = n.MaxEquipmentLevel;
		itemUser.StoredMana = n.StoredMana;
		return itemUser;
	}

	public static HeroNative HeroToNative(HeroUserSearch s)
	{
		HeroNative result = new HeroNative
		{
			StatModifiers = new int[10]
		};
		result.StatModifiers[0] = s.HeroHealth;
		result.StatModifiers[1] = s.HeroSpeed;
		result.StatModifiers[2] = s.HeroDamage;
		result.StatModifiers[3] = s.HeroCasting;
		result.StatModifiers[4] = s.HeroSkill1;
		result.StatModifiers[5] = s.HeroSkill2;
		result.StatModifiers[6] = s.TowerHealth;
		result.StatModifiers[7] = s.TowerSpeed;
		result.StatModifiers[8] = s.TowerDamage;
		result.StatModifiers[9] = s.TowerRange;
		result.Level = s.Level;
		result.Experience = s.Experience;
		if (!string.IsNullOrEmpty(s.HeroName))
		{
			ref NativeArray heroName = ref result.HeroName;
			heroName = new NativeArray(s.HeroName.Length + 1);
		}
		return result;
	}

	public static HeroNative HeroToNative(HeroUser s)
	{
		HeroNative result = new HeroNative
		{
			StatModifiers = new int[10]
		};
		result.StatModifiers[0] = s.HeroHealth;
		result.StatModifiers[1] = s.HeroSpeed;
		result.StatModifiers[2] = s.HeroDamage;
		result.StatModifiers[3] = s.HeroCasting;
		result.StatModifiers[4] = s.HeroSkill1;
		result.StatModifiers[5] = s.HeroSkill2;
		result.StatModifiers[6] = s.TowerHealth;
		result.StatModifiers[7] = s.TowerSpeed;
		result.StatModifiers[8] = s.TowerDamage;
		result.StatModifiers[9] = s.TowerRange;
		result.Color1 = HeroColorToNative(s.Color1);
		result.Color2 = HeroColorToNative(s.Color2);
		result.Color3 = HeroColorToNative(s.Color3);
		result.Level = s.Level;
		result.Experience = s.Experience;
		if (s.HeroName != null)
		{
			ref NativeArray heroName = ref result.HeroName;
			heroName = new NativeArray(s.HeroName.Length + 1);
		}
		return result;
	}

	public static HeroUser HeroToUser(HeroNative n)
	{
		HeroUser heroUser = new HeroUser();
		heroUser.HeroHealth = n.StatModifiers[0];
		heroUser.HeroSpeed = n.StatModifiers[1];
		heroUser.HeroDamage = n.StatModifiers[2];
		heroUser.HeroCasting = n.StatModifiers[3];
		heroUser.HeroSkill1 = n.StatModifiers[4];
		heroUser.HeroSkill2 = n.StatModifiers[5];
		heroUser.TowerHealth = n.StatModifiers[6];
		heroUser.TowerSpeed = n.StatModifiers[7];
		heroUser.TowerDamage = n.StatModifiers[8];
		heroUser.TowerRange = n.StatModifiers[9];
		heroUser.Color1 = HeroColorToUser(n.Color1);
		heroUser.Color2 = HeroColorToUser(n.Color2);
		heroUser.Color3 = HeroColorToUser(n.Color3);
		heroUser.Level = n.Level;
		heroUser.Experience = n.Experience;
		return heroUser;
	}

	public static TowerNative TowerToNative(TowerSearch s)
	{
		TowerNative result = default(TowerNative);
		result.CurrentHP = s.CurrentHP;
		result.MaxHP = s.MaxHP;
		result.AttackDamage = s.AttackDamage;
		result.AttackRate = s.AttackRate;
		result.AttackRange = s.AttackRange;
		return result;
	}

	public static TowerNative TowerToNative(TowerUser s, TowerNative existing)
	{
		existing.CurrentHP = s.CurrentHP;
		existing.MaxHP = s.MaxHP;
		existing.AttackDamage = s.AttackDamage;
		existing.AttackRate = s.AttackRate;
		existing.AttackRange = s.AttackRange;
		existing.AttackArc = s.AttackArc;
		existing.UpgradeLevel = s.UpgradeLevel;
		existing.MaxUpgrades = s.MaxUpgrades;
		return existing;
	}

	public static TowerUser TowerToUser(TowerNative n)
	{
		TowerUser towerUser = new TowerUser();
		towerUser.CurrentHP = n.CurrentHP;
		towerUser.MaxHP = n.MaxHP;
		towerUser.AttackDamage = n.AttackDamage;
		towerUser.AttackRate = n.AttackRate;
		towerUser.AttackRange = n.AttackRange;
		towerUser.AttackArc = n.AttackArc;
		towerUser.UpgradeLevel = n.UpgradeLevel;
		towerUser.MaxUpgrades = n.MaxUpgrades;
		return towerUser;
	}

	public static void CreateTowerMask(TowerNative s)
	{
		MaskStream = new MemoryStream();
		MaskWriter = new BinaryWriter(MaskStream);
		Search = Push(s);
		HandleMask(s.CurrentHP);
		HandleMask(s.MaxHP);
		HandleMaskFloat(s.AttackDamage);
		MaskWriter.Write(new byte[4]);
		HandleMaskFloat(s.AttackRate);
		MaskWriter.Write(new byte[44]);
		HandleMaskFloat(s.AttackRange);
		MaskWriter.Write(new byte[Marshal.SizeOf(typeof(TowerNative)) - 68]);
		Mask = MaskStream.ToArray();
		MaskWriter.Close();
	}

	private static void HandleMaskFloat(float f)
	{
		if (f == 0f)
		{
			MaskWriter.Write(0);
		}
		else
		{
			MaskWriter.Write(-1);
		}
	}

	private static DamageNative DamageToNative(DamageUser d)
	{
		return new DamageNative
		{
			DamageType = d.GetTypeValue(),
			Value = d.Value
		};
	}

	private static DamageNative64 DamageToNative64(DamageUser d)
	{
		return new DamageNative64
		{
			DamageType = d.GetTypeValue64(),
			Value = d.Value
		};
	}

	public static ItemUser ItemToUser(ItemNative64 n)
	{
		ItemUser itemUser = new ItemUser();
		itemUser.HeroHealth = n.StatModifiers[0];
		itemUser.HeroSpeed = n.StatModifiers[1];
		itemUser.HeroDamage = n.StatModifiers[2];
		itemUser.HeroCasting = n.StatModifiers[3];
		itemUser.HeroSkill1 = n.StatModifiers[4];
		itemUser.HeroSkill2 = n.StatModifiers[5];
		itemUser.TowerHealth = n.StatModifiers[6];
		itemUser.TowerSpeed = n.StatModifiers[7];
		itemUser.TowerDamage = n.StatModifiers[8];
		itemUser.TowerRange = n.StatModifiers[9];
		itemUser.Generic = DamageUser.From64(resist: true, n.DamageReductions[0]);
		itemUser.Poison = DamageUser.From64(resist: true, n.DamageReductions[1]);
		itemUser.Fire = DamageUser.From64(resist: true, n.DamageReductions[2]);
		itemUser.Lightning = DamageUser.From64(resist: true, n.DamageReductions[3]);
		itemUser.Damage = n.WeaponDamageBonus;
		itemUser.RangedDamage = n.WeaponAltDamageBonus;
		itemUser.ElementalDamage = DamageUser.From64(resist: false, n.WeaponAdditionalDamage);
		itemUser.Blocking = n.WeaponBlockingBonus;
		itemUser.Knockback = n.WeaponKnockbackBonus;
		itemUser.ChargeSpeed = n.WeaponChargeSpeedBonus;
		itemUser.ShotsPerSecond = n.WeaponShotsPerSecondBonus;
		itemUser.NumberOfProjectiles = n.WeaponNumberOfProjectilesBonus;
		itemUser.SpeedOfProjectiles = n.WeaponSpeedOfProjectilesBonus;
		itemUser.ClipAmmo = n.WeaponClipAmmoBonus;
		itemUser.ReloadSpeed = n.WeaponReloadSpeedBonus;
		itemUser.Quality1 = n.NameIndex_Base;
		itemUser.Quality2 = n.NameIndex_QualityDescriptor;
		itemUser.Quality3 = n.NameIndex_DamageReduction;
		itemUser.QualityFlag = n.Mystery;
		itemUser.LevelRequirement = n.ManualLR;
		itemUser.Color1Override = LinearColorToUser(n.PrimaryColorOverride);
		itemUser.Color2Override = LinearColorToUser(n.SecondaryColorOverride);
		itemUser.DrawScale = n.WeaponDrawScaleMultiplier;
		itemUser.SwingSpeed = n.WeaponSwingSpeedMultiplier;
		itemUser.ID1 = n.EquipmentID1;
		itemUser.ID2 = n.EquipmentID2;
		itemUser.Rating = n.MyRating;
		itemUser.RatingPercent = n.MyRatingPercent;
		itemUser.EquipmentType = n.EquipmentType;
		itemUser.EquipmentTemplate = n.EquipmentTemplate.ToString("X");
		itemUser.MaximumValue = n.MaximumSellWorth;
		itemUser.MinimumValue = n.MinimumSellWorth;
		itemUser.Level = n.Level;
		itemUser.MaxLevel = n.MaxEquipmentLevel;
		itemUser.StoredMana = n.StoredMana;
		return itemUser;
	}

	public static ItemNative64 ItemToNative64(ItemUser s)
	{
		ItemNative64 result = new ItemNative64
		{
			StatModifiers = new int[10],
			DamageReductions = new DamageNative64[4],
			R1 = new byte[3],
			R2 = new byte[5],
			_InstancePad = new byte[172],
		};
		result.StatModifiers[0] = s.HeroHealth;
		result.StatModifiers[1] = s.HeroSpeed;
		result.StatModifiers[2] = s.HeroDamage;
		result.StatModifiers[3] = s.HeroCasting;
		result.StatModifiers[4] = s.HeroSkill1;
		result.StatModifiers[5] = s.HeroSkill2;
		result.StatModifiers[6] = s.TowerHealth;
		result.StatModifiers[7] = s.TowerSpeed;
		result.StatModifiers[8] = s.TowerDamage;
		result.StatModifiers[9] = s.TowerRange;
		result.DamageReductions[0] = DamageToNative64(s.Generic);
		result.DamageReductions[1] = DamageToNative64(s.Poison);
		result.DamageReductions[2] = DamageToNative64(s.Fire);
		result.DamageReductions[3] = DamageToNative64(s.Lightning);
		result.WeaponDamageBonus = s.Damage;
		result.WeaponNumberOfProjectilesBonus = s.NumberOfProjectiles;
		result.WeaponSpeedOfProjectilesBonus = s.SpeedOfProjectiles;
		result.WeaponAdditionalDamage = DamageToNative64(s.ElementalDamage);
		result.WeaponDrawScaleMultiplier = s.DrawScale;
		result.WeaponSwingSpeedMultiplier = s.SwingSpeed;
		result.WeaponReloadSpeedBonus = s.ReloadSpeed;
		result.WeaponKnockbackBonus = s.Knockback;
		result.WeaponAltDamageBonus = s.RangedDamage;
		result.WeaponBlockingBonus = s.Blocking;
		result.WeaponClipAmmoBonus = s.ClipAmmo;
		result.WeaponChargeSpeedBonus = s.ChargeSpeed;
		result.WeaponShotsPerSecondBonus = s.ShotsPerSecond;
		result.NameIndex_Base = s.Quality1;
		result.NameIndex_QualityDescriptor = s.Quality2;
		result.NameIndex_DamageReduction = s.Quality3;
		result.Mystery = s.QualityFlag;
		result.ManualLR = s.LevelRequirement;
		result.PrimaryColorSet = IndexOfColor(ColorTable1, s.Color1);
		result.SecondaryColorSet = IndexOfColor(ColorTable2, s.Color2);
		result.PrimaryColorOverride = LinearColorToNative(s.Color1Override);
		result.SecondaryColorOverride = LinearColorToNative(s.Color2Override);
		result.MaximumSellWorth = s.MaximumValue;
		result.MinimumSellWorth = s.MinimumValue;
		result.MaxEquipmentLevel = s.MaxLevel;
		result.Level = s.Level;
		result.StoredMana = s.StoredMana;
		result.EquipmentID1 = s.ID1;
		result.EquipmentID2 = s.ID2;
		result.MyRating = s.Rating;
		result.MyRatingPercent = s.RatingPercent;
		result.EquipmentType = s.EquipmentType;
		long.TryParse(s.EquipmentTemplate, NumberStyles.HexNumber, null, out var tmpl);
		result.EquipmentTemplate = tmpl;
		return result;
	}

	public static HeroUser HeroToUser(HeroNative64 n)
	{
		return new HeroUser
		{
			HeroHealth = n.StatModifiers[0],
			HeroSpeed = n.StatModifiers[1],
			HeroDamage = n.StatModifiers[2],
			HeroCasting = n.StatModifiers[3],
			HeroSkill1 = n.StatModifiers[4],
			HeroSkill2 = n.StatModifiers[5],
			TowerHealth = n.StatModifiers[6],
			TowerSpeed = n.StatModifiers[7],
			TowerDamage = n.StatModifiers[8],
			TowerRange = n.StatModifiers[9],
			Color1 = HeroColorToUser(n.Color1),
			Color2 = HeroColorToUser(n.Color2),
			Color3 = HeroColorToUser(n.Color3),
			Level = n.Level,
			Experience = n.Experience,
		};
	}

	public static HeroNative64 HeroToNative64(HeroUser s)
	{
		var result = new HeroNative64
		{
			StatModifiers = new int[10],
			R1 = new byte[56],
			R2 = new byte[16],
		};
		result.StatModifiers[0] = s.HeroHealth;
		result.StatModifiers[1] = s.HeroSpeed;
		result.StatModifiers[2] = s.HeroDamage;
		result.StatModifiers[3] = s.HeroCasting;
		result.StatModifiers[4] = s.HeroSkill1;
		result.StatModifiers[5] = s.HeroSkill2;
		result.StatModifiers[6] = s.TowerHealth;
		result.StatModifiers[7] = s.TowerSpeed;
		result.StatModifiers[8] = s.TowerDamage;
		result.StatModifiers[9] = s.TowerRange;
		result.Color1 = HeroColorToNative(s.Color1);
		result.Color2 = HeroColorToNative(s.Color2);
		result.Color3 = HeroColorToNative(s.Color3);
		result.Level = s.Level;
		result.Experience = s.Experience;
		if (s.HeroName != null)
			result.HeroName = new NativeArray64(s.HeroName.Length + 1);
		return result;
	}

	public static LinearColorNative[] GetLinearColors(NativeArray64 arr)
	{
		var list = new List<LinearColorNative>();
		if (arr.CurrentLength < 1 || arr.CurrentLength > 4096 || arr.Address < 0x10000L)
			return list.ToArray();
		int sz = Marshal.SizeOf(typeof(LinearColorNative));
		byte[] array = Instance.ReadMemory(arr.Address, arr.CurrentLength * sz);
		for (int i = 0; i + sz <= array.Length; i += sz)
		{
			list.Add(new LinearColorNative
			{
				R = BitConverter.ToSingle(array, i),
				G = BitConverter.ToSingle(array, i + 4),
				B = BitConverter.ToSingle(array, i + 8),
				A = BitConverter.ToSingle(array, i + 12)
			});
		}
		return list.ToArray();
	}

	public static string ReadFString(long fstringAddr)
	{
		if (!Instance.ReadTArray(fstringAddr, out long ptr, out int num, out _))
			return string.Empty;
		if (num < 2 || ptr < 0x10000L || num > 16384)
			return string.Empty;
		byte[]? b = Instance.TryReadMemory(ptr, (num - 1) * 2);
		return b == null ? string.Empty : Unicode.GetString(b);
	}

	public static string ReadItemString(long itemAddr, string fieldName)
	{
		int off = Instance.TargetIs64Bit ? OffsetOf<ItemNative64>(fieldName) : OffsetOf<ItemNative>(fieldName);
		return ReadFString(itemAddr + off);
	}

	public static string ReadHeroString(long heroNativeAddr, string fieldName)
	{
		int off = Instance.TargetIs64Bit ? OffsetOf<HeroNative64>(fieldName) : OffsetOf<HeroNative>(fieldName);
		return ReadFString(heroNativeAddr + off);
	}

	// Note: 64-bit DD1 uses tbbmalloc.dll, which crashes (0xC0000005 in scalable_free)
	// if an FString pointer is replaced with a VirtualAllocEx page. All 64-bit string
	// writes must stay in-place via WriteUniInPlace(NativeArray64, string).
	public static NativeArray64 WriteUniInPlace(NativeArray64 existing, string data)
	{
		if (existing.Address < 0x10000L || existing.MaximumLength < data.Length + 1)
			return existing;
		byte[] array = ToUnicode(data);
		byte[] withNull = new byte[array.Length + 2];
		Array.Copy(array, withNull, array.Length);
		Instance.WriteMemory(existing.Address, withNull);
		existing.CurrentLength = data.Length + 1;
		return existing;
	}

	public static ItemUser ReadItemUser(long itemAddr)
	{
		if (Instance.TargetIs64Bit)
		{
			var n = Push<ItemNative64>(Instance.ReadMemory(itemAddr, Marshal.SizeOf(typeof(ItemNative64))));
			return ItemToUser(n);
		}
		else
		{
			var n = Push<ItemNative>(Instance.ReadMemory(itemAddr, Marshal.SizeOf(typeof(ItemNative))));
			return ItemToUser(n);
		}
	}

	public static HeroUser ReadHeroUser(long heroNativeAddr)
	{
		if (Instance.TargetIs64Bit)
		{
			var n = Push<HeroNative64>(Instance.ReadMemory(heroNativeAddr, Marshal.SizeOf(typeof(HeroNative64))));
			return HeroToUser(n);
		}
		else
		{
			var n = Push<HeroNative>(Instance.ReadMemory(heroNativeAddr, Marshal.SizeOf(typeof(HeroNative))));
			return HeroToUser(n);
		}
	}

	public static string AddressToString(long pointer)
	{
		return Instance.TargetIs64Bit
			? "0x" + pointer.ToString("X").PadLeft(12, '0')
			: "0x" + unchecked((uint)pointer).ToString("X").PadLeft(8, '0');
	}

	public static LinearColorNative LinearColorToNative(LinearColor s)
	{
		if (s == null)
		{
			return new LinearColorNative { A = 1f };
		}
		return new LinearColorNative
		{
			R = s.Rf,
			G = s.Gf,
			B = s.Bf,
			A = s.Af
		};
	}

	public static LinearColor LinearColorToUser(LinearColorNative n)
	{
		LinearColor linearColor = new LinearColor();
		linearColor.Rf = n.R;
		linearColor.Gf = n.G;
		linearColor.Bf = n.B;
		linearColor.Af = n.A;
		return linearColor;
	}

	// Heroes and items both use the FLinearColor (R, G, B, A) layout (the
	// items' "(A, R, G, B)" was a misaligned-struct artifact, fixed
	// 2026-09-27). Separate helpers kept so the two types don't collide.
	public static HeroColorNative HeroColorToNative(LinearColor s)
	{
		return new HeroColorNative
		{
			R = s.Rf,
			G = s.Gf,
			B = s.Bf,
			A = 1f
		};
	}

	public static LinearColor HeroColorToUser(HeroColorNative n)
	{
		LinearColor linearColor = new LinearColor();
		linearColor.Rf = n.R;
		linearColor.Gf = n.G;
		linearColor.Bf = n.B;
		return linearColor;
	}

	public static void CreateItemMask(ItemNative s, bool useDamagePointers = false)
	{
		MaskStream = new MemoryStream();
		MaskWriter = new BinaryWriter(MaskStream);
		Search = Push(s);
		MaskWriter.Write(new byte[8]);
		int num = s.StatModifiers.Length - 1;
		for (int i = 0; i <= num; i++)
		{
			HandleMask(s.StatModifiers[i]);
		}
		int num2 = s.DamageReductions.Length - 1;
		for (int j = 0; j <= num2; j++)
		{
			if (useDamagePointers)
			{
				MaskWriter.Write(-1);
			}
			else
			{
				MaskWriter.Write(0u);
			}
			HandleMask(s.DamageReductions[j].Value);
		}
		MaskWriter.Write(0u);
		HandleMask(s.WeaponNumberOfProjectilesBonus);
		HandleMask(s.WeaponSpeedOfProjectilesBonus);
		MaskWriter.Write(new byte[24]);
		HandleMask(s.WeaponReloadSpeedBonus);
		HandleMask(s.WeaponKnockbackBonus);
		MaskWriter.Write(new byte[20]);
		HandleMask(s.WeaponChargeSpeedBonus);
		MaskWriter.Write(new byte[14]);
		if (s.EquipmentType == EquipmentType.All || useDamagePointers)
		{
			MaskWriter.Write((byte)0);
		}
		else
		{
			MaskWriter.Write(byte.MaxValue);
		}
		MaskWriter.Write(new byte[73]);
		HandleMask(s.MaxEquipmentLevel);
		MaskWriter.Write(new byte[12]);
		MaskWriter.Write(0);
		HandleMask(s.Description.CurrentLength);
		HandleMask(s.Description.MaximumLength);
		MaskWriter.Write(new byte[164]);
		MaskWriter.Write(new byte[12]);
		MaskWriter.Write(new byte[12]);
		MaskWriter.Write(0u);
		HandleMask(s.Level);
		MaskWriter.Write(new byte[36]);
		Mask = MaskStream.ToArray();
		MaskWriter.Close();
	}

	public static void CreateHeroMask(HeroNative s)
	{
		MaskStream = new MemoryStream();
		MaskWriter = new BinaryWriter(MaskStream);
		s.MaxLevel = 100;
		s.MaxDemoLevel = 10;
		Search = Push(s);
		int num = s.StatModifiers.Length - 1;
		for (int i = 0; i <= num; i++)
		{
			HandleMask(s.StatModifiers[i]);
		}
		HandleMask(s.Level);
		MaskWriter.Write(s.MaxLevel);
		MaskWriter.Write(s.MaxDemoLevel);
		HandleMask(s.Experience);
		MaskWriter.Write(new byte[40]);
		MaskWriter.Write(0);
		HandleMask(s.HeroName.CurrentLength);
		HandleMask(s.HeroName.MaximumLength);
		MaskWriter.Write(new byte[60]);
		Mask = MaskStream.ToArray();
		MaskWriter.Close();
	}

	public static void CreateMiscMask(decimal s, bool full)
	{
		MaskStream = new MemoryStream();
		MaskWriter = new BinaryWriter(MaskStream);
		MaskWriter.Write(Convert.ToInt32(s));
		if (full)
		{
			MaskWriter.Write(1);
		}
		Search = MaskStream.ToArray();
		MaskWriter.Close();
		MaskStream = new MemoryStream();
		MaskWriter = new BinaryWriter(MaskStream);
		MaskWriter.Write(-1);
		if (full)
		{
			MaskWriter.Write(-1);
		}
		Mask = MaskStream.ToArray();
		MaskWriter.Close();
	}

	private static void HandleMask(int i)
	{
		if (i == 0)
		{
			MaskWriter.Write(0);
		}
		else
		{
			MaskWriter.Write(-1);
		}
	}

	public static LinearColor SafeColorLookup(LinearColorNative[] arr, int index)
	{
		if (arr == null || arr.Length == 0)
		{
			return new LinearColor();
		}
		return LinearColorToUser(arr[Math.Min(index, arr.Length - 1)]);
	}

	public static byte IndexOfColor(LinearColorNative[] arr, LinearColor color)
	{
		if (arr == null || color == null)
		{
			return byte.MaxValue;
		}
		int num = arr.Length - 1;
		for (int i = 0; i <= num; i++)
		{
			if (Math.Abs(arr[i].R - color.Rf) < 0.001f &&
				Math.Abs(arr[i].G - color.Gf) < 0.001f &&
				Math.Abs(arr[i].B - color.Bf) < 0.001f)
			{
				return (byte)i;
			}
		}
		return byte.MaxValue;
	}

	public static LinearColorNative[] GetLinearColors(NativeArray arr)
	{
		List<LinearColorNative> list = new List<LinearColorNative>();
		// Compare as unsigned — DunDefGame is LARGEADDRESSAWARE so high-bit
		// addresses are valid user-mode pointers, not negative/invalid.
		if (arr.CurrentLength < 1 || arr.CurrentLength > 4096 || (uint)arr.Address < 0x10000u)
		{
			return list.ToArray();
		}
		int num = Marshal.SizeOf(typeof(LinearColorNative));
		byte[] array = Instance.ReadMemory(arr.Address, arr.CurrentLength * num);
		int num2 = array.Length - 1;
		int num3 = num;
		for (int i = 0; ((num3 >> 31) ^ i) <= ((num3 >> 31) ^ num2); i += num3)
		{
			list.Add(new LinearColorNative
			{
				A = BitConverter.ToSingle(array, i),
				R = BitConverter.ToSingle(array, i + 4),
				G = BitConverter.ToSingle(array, i + 8),
				B = BitConverter.ToSingle(array, i + 12)
			});
		}
		return list.ToArray();
	}

	public static string ReadUni<T>(int address, string name)
	{
		int address2 = address + OffsetOf<T>(name);
		byte[] value = Instance.ReadMemory(address2, 8);
		int address3 = BitConverter.ToInt32(value, 0);
		int num = BitConverter.ToInt32(value, 4);
		if (num < 2 || address3 == 0 || num > 16384)
		{
			return string.Empty;
		}
		num = (num - 1) * 2;
		value = Instance.ReadMemory(address3, num);
		return Unicode.GetString(value);
	}

	public static string? ReadUniDirect(int stringPtr, int charCount)
	{
		if ((uint)stringPtr < 0x10000u || charCount <= 0 || charCount > 16384)
			return null;
		int byteCount = charCount * 2;
		byte[] value = Instance.ReadMemory(stringPtr, byteCount);
		return Unicode.GetString(value);
	}

	public static NativeArray WriteUni(int address, string name, string data)
	{
		// Old path: allocate new memory. Only used as fallback now.
		byte[] array = ToUnicode(data);
		int address2 = Instance.Alloc(array.Length + 2); // +2 for UTF-16 null terminator
		Instance.WriteMemory(address2, array);
		NativeArray result = new NativeArray(data.Length + 1);
		result.Address = address2;
		return result;
	}

	public static NativeArray WriteUniInPlace(NativeArray existing, string data)
	{
		// Write string directly into the existing buffer — never changes the pointer,
		// so the game's memory manager won't crash trying to free/manage our memory.
		if ((uint)existing.Address < 0x10000u)
		{
			Log($"WriteUniInPlace: skipped, invalid address 0x{existing.Address:X8}");
			return existing;
		}
		if (existing.MaximumLength < data.Length + 1)
		{
			Log($"WriteUniInPlace: skipped, buffer too small (max={existing.MaximumLength}, need={data.Length + 1})");
			return existing;
		}
		byte[] array = ToUnicode(data);
		// UTF-16LE null terminator (2 zero bytes)
		byte[] withNull = new byte[array.Length + 2];
		Array.Copy(array, withNull, array.Length);
		Instance.WriteMemory(existing.Address, withNull);
		NativeArray result = existing;
		result.CurrentLength = data.Length + 1;
		Log($"WriteUniInPlace: wrote '{data}' ({withNull.Length} bytes) to 0x{existing.Address:X8}");
		return result;
	}

	public static byte[] ToUnicode(string data)
	{
		return Unicode.GetBytes(data);
	}

	public static int OffsetOf<T>(string name)
	{
		return Marshal.OffsetOf(typeof(T), name).ToInt32();
	}

	public static byte[] Push<T>(T item) where T : struct
	{
		byte[] array = new byte[Marshal.SizeOf(typeof(T)) - 1 + 1];
		IntPtr intPtr = Marshal.AllocCoTaskMem(array.Length);
		if (!(intPtr == IntPtr.Zero))
		{
			Marshal.StructureToPtr(item, intPtr, fDeleteOld: true);
			Marshal.Copy(intPtr, array, 0, array.Length);
			Marshal.FreeCoTaskMem(intPtr);
		}
		return array;
	}

	public static T Push<T>(byte[] data) where T : struct
	{
		IntPtr intPtr = Marshal.AllocCoTaskMem(data.Length);
		T result = default(T);
		if (!(intPtr == IntPtr.Zero))
		{
			Marshal.Copy(data, 0, intPtr, data.Length);
			result = Marshal.PtrToStructure<T>(intPtr);
			Marshal.FreeCoTaskMem(intPtr);
		}
		return result;
	}

	public static string AddressToString(int pointer)
	{
		return "0x" + pointer.ToString("X").PadLeft(8, '0');
	}

	private static Process? GetProcess(bool notify)
	{
		Process[] processesByName = Process.GetProcessesByName("DunDefGame");
		if (processesByName.Length == 1)
		{
			return processesByName[0];
		}
		if (processesByName.Length > 1)
		{
			// The chooser is modal too, so a repeating caller must never
			// reach it — same stacking softlock as the error dialog, and
			// notify:false is exactly the "don't put a window in front of
			// the user" contract. Fail quietly instead; once the user
			// attaches through any interactive path the cached handle
			// serves the repeating callers.
			if (!notify) return null;
			// Let the WPF layer handle process selection via the event.
			return OnChooseProcess?.Invoke(processesByName);
		}
		return null;
	}

	// notify:false attaches silently — for callers on a repeating path (the
	// 50 ms UI timer, a background loop). A modal raised from such a path
	// pumps the message loop, so the caller runs again BEHIND the dialog and
	// raises the next one, stacking dialogs until the app can't be closed.
	// Repeating callers must pass false and report failure in the UI instead.
	public static bool OpenProcess(bool notify = true)
	{
		// Reuse the existing attachment only while it is provably still the
		// live game. A restarted DD1 gets a NEW pid while a cached Process
		// object can still report !HasExited and the Scanner's stale handle
		// can still "look" open — that combination is the "have to restart
		// the program" bug (every Base.Instance read then throws). So we
		// also re-confirm the live DunDefGame pid still matches the one the
		// Scanner was opened against. That re-check enumerates processes
		// (~10-50 ms) and some callers run on the 50 ms timer (SimulateG),
		// so it is throttled — between checks the cheap HasExited fast-path
		// is used; worst case a restart is detected ~1.5 s late, vs never.
		if (LastProcess != null && Instance.Handle != IntPtr.Zero)
		{
			bool exited;
			try { exited = LastProcess.HasExited; } catch { exited = true; }
			if (!exited)
			{
				if ((DateTime.Now - _lastAttachVerify).TotalMilliseconds < 1500)
					return true;
				_lastAttachVerify = DateTime.Now;
				bool stillLive = false;
				foreach (var p in Process.GetProcessesByName("DunDefGame"))
				{
					if (p.Id == LastProcess.Id) stillLive = true;
					try { p.Dispose(); } catch { }
				}
				if (stillLive) return true;
				// pid no longer live → fall through and re-attach.
			}
		}
		Process? process = GetProcess(notify);
		if (process == null)
		{
			if (notify)
				OnMessage?.Invoke(
					"Unable to find the 'DunDefGame.exe' process — is Dungeon Defenders running?",
					"Error");
			return false;
		}
		// Drop the dead handle/state before reopening so a game restart
		// doesn't leak a process handle each time.
		try { if (Instance.Handle != IntPtr.Zero) Instance.CloseProcess(); } catch { }
		LastProcess = process;
		MainWindow = LastProcess.MainWindowHandle;
		try
		{
			Instance.OpenProcess(process.Id);
		}
		catch (Exception ex)
		{
			// Scanner.OpenProcess THROWS when the handle can't be opened —
			// most often UnauthorizedAccessException ("Please run this program
			// as an administrator") because DD1 is elevated and this tool is
			// not. That exception used to escape into async void click
			// handlers and DispatcherTimer ticks, where the shipped x86 build
			// has no global handler at all (App registers one only on ARM64,
			// and even that sets Handled=false) — so a denied attach crashed
			// the app AND buried the one message that tells the user how to
			// fix it. Attach failure is a normal outcome, not a crash: reset
			// the half-set state and report it like any other.
			LastProcess = null;
			MainWindow = IntPtr.Zero;
			LogEvent($"Attach FAILED: {ex.GetType().Name}: {ex.Message}");
			if (notify) OnMessage?.Invoke(ex.Message, "Error");
			return false;
		}
		_lastAttachVerify = DateTime.Now;
		LogGameAttach(process.Id);
		return true;
	}
}
