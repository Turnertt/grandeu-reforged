using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;

internal class Scanner
{
	public delegate void ProgressChangeDG(int value);

	public struct PAGE
	{
		private IntPtr _Base;

		private int _Size;

		public IntPtr Base => _Base;

		public int Size => _Size;

		public PAGE(IntPtr @base, int size)
		{
			this = default(PAGE);
			_Base = @base;
			_Size = size;
		}
	}

	// 64-bit MEMORY_BASIC_INFORMATION layout (48 bytes). Both x64 and ARM64
	// builds are 64-bit processes, so VirtualQueryEx always returns the 64-bit
	// struct regardless of whether the target DunDefGame.exe is 32-bit or 64-bit.
	[StructLayout(LayoutKind.Sequential)]
	private struct INFORMATION
	{
		public IntPtr BaseAddress;
		public IntPtr AllocationBase;
		public uint AllocationProtect;
		public ushort PartitionId;
		private ushort _pad;
		public IntPtr RegionSizeNative;
		public uint State;
		public uint Protect;
		public uint Type;
		public int RegionSize => (int)Math.Min(RegionSizeNative.ToInt64(), int.MaxValue);
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct MODULEINFO
	{
		public IntPtr lpBaseOfDll;
		public uint SizeOfImage;
		public IntPtr EntryPoint;
	}

	public ProgressChangeDG ProgressChangeEvent;

	private readonly List<PAGE> _Pages;

	private List<long> _Results;

	private int PID;

	private byte[] _Mask = Array.Empty<byte>();

	private byte[] _Search = Array.Empty<byte>();

	private byte[] _Data = Array.Empty<byte>();

	private bool HandleMask;

	private int MaskIndex;

	public IntPtr Handle { get; set; }

	// Changes on every successful attach, even if Windows reuses a PID/handle.
	public long AttachmentGeneration { get; private set; }

	// Target process bitness and main-module bounds, detected at attach time.
	// A 64-bit GrandeuReforged process can inspect both 32-bit and 64-bit DD1.
	public bool TargetIs64Bit { get; private set; }
	public int PtrSize => TargetIs64Bit ? 8 : 4;
	public int TArraySize => TargetIs64Bit ? 16 : 12;
	public long ModuleBase { get; private set; } = 0x00400000L;
	public int ModuleSize { get; private set; } = 0x01C00000;

	public PAGE[] Pages => _Pages.ToArray();

	public long[] Results64
	{
		get => _Results.ToArray();
		set => _Results = new List<long>(value);
	}

	// Legacy int[] projection (kept for 32-bit raw search compatibility).
	public int[] Results
	{
		get
		{
			var arr = new int[_Results.Count];
			for (int i = 0; i < _Results.Count; i++) arr[i] = unchecked((int)_Results[i]);
			return arr;
		}
		set
		{
			_Results = new List<long>(value.Length);
			for (int i = 0; i < value.Length; i++) _Results.Add((uint)value[i]);
		}
	}

	public bool Scanning { get; set; }

	public Scanner(ProgressChangeDG progressChange)
	{
		_Pages = new List<PAGE>();
		_Results = new List<long>();
		ProgressChangeEvent = progressChange;
	}

	public void OpenProcess(int processId)
	{
		PID = processId;
		Handle = OpenProcess(1080u, inherit: false, processId);
		if (Handle == IntPtr.Zero)
		{
			int lastWin32Error = Marshal.GetLastWin32Error();
			if (lastWin32Error == 5)
			{
				throw new UnauthorizedAccessException("Please run this program as an administrator.");
			}
			throw new Exception(lastWin32Error.ToString());
		}
		else
		{
			DetectTargetLayout(Handle);
			AttachmentGeneration++;
			_Data = new byte[0];
		}
	}

	private void DetectTargetLayout(IntPtr handle)
	{
		bool is64 = false;
		try
		{
			if (IsWow64Process(handle, out bool wow64))
				is64 = !wow64;
		}
		catch { is64 = false; }

		TargetIs64Bit = is64;
		ModuleBase = is64 ? 0x140000000L : 0x00400000L;
		ModuleSize = is64 ? 0x02000000 : 0x01C00000;

		try
		{
			var mods = new IntPtr[1];
			uint flags = is64 ? 0x02u : 0x01u; // LIST_MODULES_64BIT / LIST_MODULES_32BIT
			if (EnumProcessModulesEx(handle, mods, (uint)IntPtr.Size, out _, flags) && mods[0] != IntPtr.Zero)
			{
				if (GetModuleInformation(handle, mods[0], out MODULEINFO mi, (uint)Marshal.SizeOf<MODULEINFO>()))
				{
					long b = mi.lpBaseOfDll.ToInt64();
					if (b > 0) ModuleBase = b;
					if (mi.SizeOfImage > 0x10000) ModuleSize = (int)Math.Min(mi.SizeOfImage, int.MaxValue);
				}
			}
		}
		catch { /* keep safe non-ASLR fallback */ }
	}

	public void CloseProcess()
	{
		CloseHandle(Handle);
		Handle = IntPtr.Zero;
		_Pages.Clear();
		_Results.Clear();
		_Mask = Array.Empty<byte>();
		_Data = Array.Empty<byte>();
		_Search = Array.Empty<byte>();
	}

	public bool IsHeapPtr(long p)
	{
		if (TargetIs64Bit)
		{
			ulong u = (ulong)p;
			return u >= 0x0000000000100000UL && u < 0x00007FFFFFFFFFFFUL;
		}
		else
		{
			ulong u = (ulong)p;
			return u >= 0x01000000UL && u < 0xFFFE0000UL;
		}
	}

	public bool IsCodePtr(long p)
	{
		long b = ModuleBase;
		return p >= b && p < b + ModuleSize;
	}

	public void ScanPages()
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		_Pages.Clear();
		Scanning = true;
		ulong cursor = 0;
		ulong limit = TargetIs64Bit ? 0x00007FFFFFFFFFFFUL : 0x000000007FFFFFFFUL;
		int mbiSize = Marshal.SizeOf<INFORMATION>();
		while (cursor < limit)
		{
			INFORMATION information = default(INFORMATION);
			if (QueryExNative(Handle, new IntPtr((long)cursor), ref information, (UIntPtr)mbiSize) == UIntPtr.Zero)
			{
				break;
			}
			long regSize = information.RegionSizeNative.ToInt64();
			if ((ulong)information.State == 4096 && (ulong)information.Type == 131072 && (ulong)information.Protect == 4 && regSize > 0 && regSize <= 64 * 1024 * 1024)
			{
				_Pages.Add(new PAGE(information.BaseAddress, (int)regSize));
			}
			ulong next = (ulong)information.BaseAddress.ToInt64() + (ulong)Math.Max(regSize, 0x1000L);
			if (next <= cursor || next > limit) break;
			cursor = next;
		}
		Scanning = false;
	}

	public void FirstScan(byte[] search, int index = 0, int step = 4, byte[]? mask = null)
	{
		CheckParameters(search, mask);
		if (step == 0)
		{
			throw new ArgumentOutOfRangeException();
		}
		_Results.Clear();
		Scanning = true;
		ProgressChangeEvent(0);
		int pageCount = _Pages.Count;
		int num = pageCount - 1;
		int length = default(int);
		for (int i = 0; i <= num; i++)
		{
			PAGE page = _Pages[i];
			int size = page.Size;
			if (size >= search.Length + index)
			{
				long baseAddr = page.Base.ToInt64();
				Array.Resize(ref _Data, size);
				if (ReadMem(Handle, baseAddr, _Data, _Data.Length, ref length))
				{
					int num3 = length - search.Length;
					for (int j = index; ((step >> 31) ^ j) <= ((step >> 31) ^ num3); j += step)
					{
						if (ScanData(j))
						{
							_Results.Add(baseAddr + j);
						}
					}
				}
			}
			ProgressChangeEvent((int)Math.Round((double)(i + 1) / (double)pageCount * 100.0));
		}
		Scanning = false;
		ProgressChangeEvent(100);
	}

	public void NextScan(byte[] search, byte[]? mask = null)
	{
		CheckParameters(search, mask);
		if (_Results.Count == 0)
		{
			throw new ArgumentOutOfRangeException();
		}
		ProgressChangeEvent(0);
		int count = _Results.Count;
		Scanning = true;
		Array.Resize(ref _Data, search.Length);
		bool flag = default(bool);
		int num2 = default(int);
		int num4 = default(int);
		int length = default(int);
		while (!flag && _Results.Count != 0)
		{
			flag = true;
			int num = num2;
			int num3 = _Results.Count - 1;
			for (int i = num; i <= num3; i++)
			{
				num2 = i;
				num4++;
				flag = ReadMem(Handle, _Results[i], _Data, _Data.Length, ref length) && ScanData(0);
				if (!flag)
				{
					_Results.RemoveAt(i);
					break;
				}
				ProgressChangeEvent((int)Math.Round((double)num4 / (double)count * 100.0));
			}
		}
		Scanning = false;
		ProgressChangeEvent(100);
	}

	private bool ScanData(int offset)
	{
		if (HandleMask)
		{
			int maskIndex = MaskIndex;
			int num = _Search.Length - 1;
			for (int i = maskIndex; i <= num; i++)
			{
				if (_Mask[i] == byte.MaxValue && _Data[offset + i] != _Search[i])
				{
					return false;
				}
			}
		}
		else
		{
			int num2 = _Search.Length - 1;
			for (int j = 0; j <= num2; j++)
			{
				if (_Data[offset + j] != _Search[j])
				{
					return false;
				}
			}
		}
		return true;
	}

	private void CheckParameters(byte[] search, byte[]? mask)
	{
		_Search = search;
		_Mask = mask ?? Array.Empty<byte>();
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		if (search.Length == 0)
		{
			throw new ArgumentOutOfRangeException();
		}
		if (mask != null)
		{
			if (search.Length != mask.Length)
			{
				throw new ArgumentOutOfRangeException();
			}
			if (!CheckMask(mask))
			{
				throw new FormatException();
			}
			HandleMask = true;
		}
		else
		{
			HandleMask = false;
		}
	}

	private bool CheckMask(byte[] mask)
	{
		int num = mask.Length - 1;
		for (int i = 0; i <= num; i++)
		{
			if (mask[i] == byte.MaxValue)
			{
				MaskIndex = i;
				return true;
			}
		}
		return false;
	}

	public byte[] ReadMemory(long address, int length)
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		if (length < 1)
		{
			throw new ArgumentOutOfRangeException();
		}
		byte[] array = new byte[length];
		int length2 = default(int);
		if (!ReadMem(Handle, address, array, array.Length, ref length2))
		{
			throw new Exception(Marshal.GetLastWin32Error().ToString());
		}
		return array;
	}

	public byte[] ReadMemory(int address, int length)
		=> ReadMemory((long)(uint)address, length);

	public byte[]? TryReadMemory(long address, int length)
	{
		if (Handle == IntPtr.Zero || address <= 0 || length < 1) return null;
		byte[] array = new byte[length];
		int read = 0;
		if (!ReadMem(Handle, address, array, length, ref read) || read < length)
			return null;
		return array;
	}

	public long ReadPtr(long address)
	{
		int sz = PtrSize;
		byte[]? b = TryReadMemory(address, sz);
		if (b == null) return 0;
		return sz == 8 ? BitConverter.ToInt64(b, 0) : (long)BitConverter.ToUInt32(b, 0);
	}

	public bool ReadTArray(long address, out long data, out int count, out int max)
	{
		data = 0; count = 0; max = 0;
		int sz = TArraySize;
		byte[]? b = TryReadMemory(address, sz);
		if (b == null) return false;
		if (sz == 8 + 8)
		{
			data = BitConverter.ToInt64(b, 0);
			count = BitConverter.ToInt32(b, 8);
			max = BitConverter.ToInt32(b, 12);
		}
		else
		{
			data = BitConverter.ToUInt32(b, 0);
			count = BitConverter.ToInt32(b, 4);
			max = BitConverter.ToInt32(b, 8);
		}
		return true;
	}

	public uint ReadU32(long address)
	{
		byte[]? b = TryReadMemory(address, 4);
		return b == null ? 0u : BitConverter.ToUInt32(b, 0);
	}

	public int ReadI32(long address)
	{
		byte[]? b = TryReadMemory(address, 4);
		return b == null ? 0 : BitConverter.ToInt32(b, 0);
	}

	public void WriteMemory(long address, byte[] data)
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		Modinator.SaveBackup.OnGameWrite();
		if (data.Length == 0)
		{
			throw new ArgumentOutOfRangeException();
		}
		int length = default(int);
		if (!WriteMem(Handle, address, data, data.Length, ref length))
		{
			throw new Exception(Marshal.GetLastWin32Error().ToString());
		}
	}

	public void WriteMemory(int address, byte[] data)
		=> WriteMemory((long)(uint)address, data);

	public long Alloc64(int length)
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		if (length < 1)
		{
			throw new ArgumentOutOfRangeException();
		}
		IntPtr ptr = AllocExNative(Handle, IntPtr.Zero, (UIntPtr)length, 12288, 4);
		if (ptr == IntPtr.Zero)
		{
			throw new Exception(Marshal.GetLastWin32Error().ToString());
		}
		return ptr.ToInt64();
	}

	public int Alloc(int length) => unchecked((int)Alloc64(length));

	public void Free(long address)
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		if (address <= 0)
		{
			throw new ArgumentOutOfRangeException();
		}
		if (!FreeExNative(Handle, new IntPtr(address), UIntPtr.Zero, 32768))
		{
			throw new Exception(Marshal.GetLastWin32Error().ToString());
		}
	}

	public void Free(int address) => Free((long)(uint)address);

	public void Suspend()
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		Process processById = Process.GetProcessById(PID);
		foreach (ProcessThread thread in processById.Threads)
		{
			IntPtr intPtr = OpenThread(2u, inherit: false, thread.Id);
			if (!(intPtr == IntPtr.Zero))
			{
				try
				{
					SuspendThread(intPtr);
				}
				finally
				{
					CloseHandle(intPtr);
				}
			}
		}
	}

	public void Resume()
	{
		if (Handle == IntPtr.Zero)
		{
			throw new InvalidOperationException();
		}
		Process processById = Process.GetProcessById(PID);
		foreach (ProcessThread thread in processById.Threads)
		{
			IntPtr intPtr = OpenThread(2u, inherit: false, thread.Id);
			if (!(intPtr == IntPtr.Zero))
			{
				try
				{
					ResumeThread(intPtr);
				}
				finally
				{
					CloseHandle(intPtr);
				}
			}
		}
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern IntPtr OpenProcess(uint access, bool inherit, int process);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern IntPtr OpenThread(uint access, bool inherit, int thread);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern int SuspendThread(IntPtr handle);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern int ResumeThread(IntPtr handle);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

	[DllImport("psapi.dll", SetLastError = true)]
	private static extern bool EnumProcessModulesEx(IntPtr hProcess, [Out] IntPtr[] lphModule, uint cb, out uint lpcbNeeded, uint dwFilterFlag);

	[DllImport("psapi.dll", SetLastError = true)]
	private static extern bool GetModuleInformation(IntPtr hProcess, IntPtr hModule, out MODULEINFO lpmodinfo, uint cb);

	// Zero-extend 32-bit int addresses via uint so high-half (>= 2 GB) DD1 x86
	// addresses never sign-extend into kernel space on 64-bit hosts.
	private static IntPtr Z(int v) => (IntPtr)(uint)v;

	[DllImport("kernel32.dll", EntryPoint = "VirtualQueryEx", SetLastError = true)]
	[SuppressUnmanagedCodeSecurity]
	private static extern UIntPtr QueryExNative(IntPtr handle, IntPtr addr, ref INFORMATION info, UIntPtr length);

	[DllImport("kernel32.dll", EntryPoint = "VirtualAllocEx", SetLastError = true)]
	private static extern IntPtr AllocExNative(IntPtr handle, IntPtr addr, UIntPtr length, int type, int protect);

	[DllImport("kernel32.dll", EntryPoint = "VirtualFreeEx", SetLastError = true)]
	private static extern bool FreeExNative(IntPtr handle, IntPtr addr, UIntPtr length, int type);

	[DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", SetLastError = true)]
	[SuppressUnmanagedCodeSecurity]
	private static extern bool ReadMemNative(IntPtr handle, IntPtr addr, byte[] data, UIntPtr nSize, out UIntPtr nRead);

	public static bool ReadMem(IntPtr handle, long @base, byte[] data, int dataLength, ref int length)
	{
		bool ok = ReadMemNative(handle, new IntPtr(@base), data, (UIntPtr)dataLength, out var nRead);
		length = (int)nRead.ToUInt64();
		return ok;
	}

	public static bool ReadMem(IntPtr handle, int @base, byte[] data, int dataLength, ref int length)
		=> ReadMem(handle, (long)(uint)@base, data, dataLength, ref length);

	[DllImport("kernel32.dll", EntryPoint = "WriteProcessMemory", SetLastError = true)]
	[SuppressUnmanagedCodeSecurity]
	private static extern bool WriteMemNative(IntPtr handle, IntPtr addr, byte[] data, UIntPtr nSize, out UIntPtr nWritten);

	public static bool WriteMem(IntPtr handle, long @base, byte[] data, int dataLength, ref int length)
	{
		bool ok = WriteMemNative(handle, new IntPtr(@base), data, (UIntPtr)dataLength, out var nWritten);
		length = (int)nWritten.ToUInt64();
		return ok;
	}

	public static bool WriteMem(IntPtr handle, int @base, byte[] data, int dataLength, ref int length)
		=> WriteMem(handle, (long)(uint)@base, data, dataLength, ref length);

	[DllImport("kernel32.dll")]
	private static extern bool CloseHandle(IntPtr handle);
}
