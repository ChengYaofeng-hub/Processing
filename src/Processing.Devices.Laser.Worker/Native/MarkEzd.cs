using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Processing.Core.Jobs;
using Processing.Devices.Laser.Protocol;

namespace Processing.Devices.Laser.Worker.Native;

internal sealed class MarkEzd : IDisposable
{
    // 按随现场目录提供的 x86 DLL 核对，字符串使用 UTF-16，Windows BOOL 使用 32 位整数。
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal delegate int Initial2Fn(string directory, int testMode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NoArgsFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int IndexFn(int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal delegate int TextFn(string text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal delegate int EntityNameFn(int index, [Out] StringBuilder name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal delegate int BoundsFn(string name, out double minX, out double minY,
        out double maxX, out double maxY, out double z);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal delegate int AddPointsFn([In] double[] xy, int pointCount, string name, int pen);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    internal delegate int AddCurveFn([In] double[] xy, int pointCount, string name, int pen, int hatch);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ReadPortFn(out ushort word);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint PreviewFn(int width, int height);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MarkPointFn(double x, double y, double delayMs, int pen);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPenFn(int pen, out int repeat, out double speed, out double power, out double current,
        out int frequency, out double pulseWidth, out int startDelay, out int laserOffDelay, out int endDelay,
        out int polygonDelay, out double jumpSpeed, out int jumpPositionDelay, out int jumpDistanceDelay,
        out double endCompensation, out double accelerationDistance, out double pointTime, out int pulsePointMode,
        out int pulseCount, out double flySpeed);

    private readonly nint _module;

    public MarkEzd(string path)
    {
        const uint dllLoadDirectory = 0x00000100;
        const uint defaultDirectories = 0x00001000;
        _module = LoadLibraryExW(path, 0, dllLoadDirectory | defaultDirectories);
        if (_module == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法加载 MarkEzd.dll（Win32 {Marshal.GetLastWin32Error()}）。");
    }

    public T Bind<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_module, "lmc1_" + name));

    public void CheckExport(string name) => NativeLibrary.GetExport(_module, "lmc1_" + name);

    public (int Code, SdkPen Settings) ReadPen(int number)
    {
        var code = Bind<GetPenFn>("GetPenParam")(number, out var repeat, out var speed, out var power, out _,
            out var frequency, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _,
            out var pointTime, out _, out _, out _);
        return (code, new(number, repeat, speed, power, frequency, pointTime));
    }

    public (int Code, SdkEntity Entity) ReadBounds(string name)
    {
        var code = Bind<BoundsFn>("GetEntSize")(name, out var minX, out var minY, out var maxX, out var maxY, out _);
        return (code, new(name, new Point2(minX, minY), new Point2(maxX, maxY)));
    }

    public static SdkPreview ReadAndReleasePreview(nint handle)
    {
        const uint bitmapObject = 7;
        if (handle == 0 || GetObjectType(handle) != bitmapObject)
            throw new InvalidOperationException("预览返回值不是可识别的 GDI HBITMAP。");

        BitmapInfo info;
        int copied;
        bool released;
        try { copied = GetObjectW(handle, Marshal.SizeOf<BitmapInfo>(), out info); }
        finally { released = DeleteObject(handle); }

        if (copied != Marshal.SizeOf<BitmapInfo>())
            throw new InvalidOperationException("GDI 未能读回预览位图信息。");
        return new(info.Width, info.Height, released);
    }

    public void Dispose() => NativeLibrary.Free(_module);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Type, Width, Height, Stride;
        public ushort Planes, BitsPerPixel;
        public nint Bits;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern uint GetObjectType(nint handle);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int GetObjectW(nint handle, int size, out BitmapInfo data);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
