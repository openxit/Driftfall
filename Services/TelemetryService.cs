using System.Diagnostics;
using System.Runtime.InteropServices;
using Driftfall.Native;

namespace Driftfall.Services;

public readonly record struct TelemetrySnapshot(double CpuPercent, double RamMegabytes, double GpuPercent);

public sealed class TelemetryService : IDisposable
{
    private readonly Process _process;
    private readonly int _pid;
    private readonly int _coreCount;

    private TimeSpan _lastCpuTime;
    private DateTime _lastSampleTime;
    private double _smoothedCpu;
    private double _smoothedGpu;

    private nint _pdhQuery;
    private nint _pdhGpuCounter;
    private bool _pdhReady;
    private nint _pdhBuffer;
    private uint _pdhBufferSize;

    public TelemetryService()
    {
        _process = Process.GetCurrentProcess();
        _pid = _process.Id;
        _coreCount = Math.Max(1, Environment.ProcessorCount);
        _lastCpuTime = _process.TotalProcessorTime;
        _lastSampleTime = DateTime.UtcNow;

        InitGpuPdh();
    }

    private void InitGpuPdh()
    {
        try
        {
            if (Win32.PdhOpenQuery(null, 0, out _pdhQuery) == 0)
            {
                string path = $@"\GPU Engine(pid_{_pid}_*)\Utilization Percentage";
                if (Win32.PdhAddEnglishCounter(_pdhQuery, path, 0, out _pdhGpuCounter) == 0)
                {
                    Win32.PdhCollectQueryData(_pdhQuery);
                    _pdhReady = true;
                }
            }
        }
        catch
        {
            _pdhReady = false;
        }
    }

    public TelemetrySnapshot Sample()
    {
        // 1. CPU % (for this process only)
        var now = DateTime.UtcNow;
        var elapsedMs = (now - _lastSampleTime).TotalMilliseconds;
        double cpuPct = _smoothedCpu;

        if (elapsedMs >= 200)
        {
            _process.Refresh();
            var currentCpu = _process.TotalProcessorTime;
            var cpuDeltaMs = (currentCpu - _lastCpuTime).TotalMilliseconds;
            var rawCpu = Math.Clamp((cpuDeltaMs / (elapsedMs * _coreCount)) * 100.0, 0.0, 100.0);
            _smoothedCpu = _smoothedCpu == 0 ? rawCpu : (_smoothedCpu * 0.45 + rawCpu * 0.55);
            cpuPct = _smoothedCpu;
            _lastCpuTime = currentCpu;
            _lastSampleTime = now;
        }

        // 2. RAM MB (Working Set / Private Usage)
        double ramMb = 0;
        var mem = new Win32.PROCESS_MEMORY_COUNTERS_EX
        {
            cb = (uint)Marshal.SizeOf<Win32.PROCESS_MEMORY_COUNTERS_EX>()
        };
        if (Win32.GetProcessMemoryInfo(Win32.GetCurrentProcess(), out mem, mem.cb))
        {
            // WorkingSetSize reflects actual resident physical memory
            ramMb = mem.WorkingSetSize / (1024.0 * 1024.0);
        }

        // 3. GPU % (for this process only via PDH GPU Engine counters)
        double gpuPct = SampleGpu();

        return new TelemetrySnapshot(cpuPct, ramMb, gpuPct);
    }

    private double SampleGpu()
    {
        if (!_pdhReady) return 0.0;

        try
        {
            if (Win32.PdhCollectQueryData(_pdhQuery) != 0)
                return _smoothedGpu;

            uint bufSize = _pdhBufferSize;
            uint itemCount = 0;
            uint status = Win32.PdhGetFormattedCounterArray(_pdhGpuCounter, Win32.PDH_FMT_DOUBLE, ref bufSize, ref itemCount, _pdhBuffer);

            if (status == Win32.PDH_MORE_DATA || bufSize > _pdhBufferSize)
            {
                if (_pdhBuffer != 0) Marshal.FreeHGlobal(_pdhBuffer);
                _pdhBuffer = Marshal.AllocHGlobal((int)bufSize);
                _pdhBufferSize = bufSize;
                status = Win32.PdhGetFormattedCounterArray(_pdhGpuCounter, Win32.PDH_FMT_DOUBLE, ref bufSize, ref itemCount, _pdhBuffer);
            }

            if (status == 0 && itemCount > 0)
            {
                double maxEngine = 0.0;
                int itemSize = Marshal.SizeOf<Win32.PDH_FMT_COUNTERVALUE_ITEM>();
                for (int i = 0; i < itemCount; i++)
                {
                    var item = Marshal.PtrToStructure<Win32.PDH_FMT_COUNTERVALUE_ITEM>(_pdhBuffer + i * itemSize);
                    if (item.FmtValue.CStatus == 0 && item.FmtValue.doubleValue > maxEngine)
                    {
                        maxEngine = item.FmtValue.doubleValue;
                    }
                }
                var clamped = Math.Clamp(maxEngine, 0.0, 100.0);
                _smoothedGpu = _smoothedGpu == 0 ? clamped : (_smoothedGpu * 0.4 + clamped * 0.6);
            }
            else
            {
                _smoothedGpu *= 0.5;
            }
        }
        catch
        {
            // Keep last valid value
        }

        return _smoothedGpu;
    }

    public void Dispose()
    {
        if (_pdhBuffer != 0)
        {
            Marshal.FreeHGlobal(_pdhBuffer);
            _pdhBuffer = 0;
        }
        if (_pdhQuery != 0)
        {
            Win32.PdhCloseQuery(_pdhQuery);
            _pdhQuery = 0;
        }
        _process.Dispose();
    }
}
