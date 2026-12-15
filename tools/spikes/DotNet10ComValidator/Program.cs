using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using ETABSv1;
using EtabsMcp.Etabs;
using EtabsMcp.Etabs.Gateway;

EtabsAssemblyResolver.Register();

var mode = args.FirstOrDefault(a => a is "--offline-check" or "--live" or "--live-attach" or "--serve-rust-probe") ?? "--offline-check";
var outIndex = Array.IndexOf(args, "--out");
var outPath = outIndex >= 0 && outIndex + 1 < args.Length ? args[outIndex + 1] : null;
var rustExeIndex = Array.IndexOf(args, "--rust-exe");
var rustExePath = rustExeIndex >= 0 && rustExeIndex + 1 < args.Length ? args[rustExeIndex + 1] : null;

var report = mode switch
{
    "--offline-check" => RunOfflineCheck(),
    "--live" => await RunLiveValidationAsync(attachOnly: false),
    "--live-attach" => await RunLiveValidationAsync(attachOnly: true),
    "--serve-rust-probe" => RunServeRustProbe(rustExePath ?? throw new ArgumentException("--rust-exe is required")),
    _ => throw new ArgumentException($"Unsupported mode: {mode}")
};

var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
if (!string.IsNullOrWhiteSpace(outPath))
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    await File.WriteAllTextAsync(outPath, json);
}
Console.WriteLine(json);
return report.AllPassed ? 0 : 1;

[MethodImpl(MethodImplOptions.NoInlining)]
static ValidationReport RunOfflineCheck()
{
    var totalSw = Stopwatch.StartNew();
    var steps = new List<StepResult>();

    steps.Add(Measure("runtime_environment", () =>
    {
        var ver = Environment.Version;
        if (ver.Major != 10)
        {
            throw new InvalidOperationException($"Expected .NET 10 runtime, got {ver}.");
        }
        if (!Environment.Is64BitProcess)
        {
            throw new InvalidOperationException("Expected 64-bit process for ETABS COM interop.");
        }
        return new
        {
            runtimeVersion = ver.ToString(),
            frameworkDescription = RuntimeInformation.FrameworkDescription,
            osDescription = RuntimeInformation.OSDescription,
            is64Bit = Environment.Is64BitProcess
        };
    }));

    steps.Add(Measure("etabsv1_dynamic_assembly_load", () =>
    {
        var localCopy = Path.Combine(AppContext.BaseDirectory, "ETABSv1.dll");
        var localCopyExists = File.Exists(localCopy);
        var asm = typeof(cHelper).Assembly;
        return new
        {
            assemblyFullName = asm.FullName,
            loadedLocation = asm.Location,
            localCopyExists,
            resolvedViaEtabsAssemblyResolver = !localCopyExists && !string.IsNullOrEmpty(asm.Location)
        };
    }));

    steps.Add(Measure("sta_thread_and_helper_instantiation", () =>
    {
        object? payload = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var apt = Thread.CurrentThread.GetApartmentState();
                if (apt != ApartmentState.STA)
                {
                    throw new InvalidOperationException($"Expected STA apartment, got {apt}.");
                }

                cHelper helper = new Helper();
                var proc = Process.GetCurrentProcess();
                proc.Refresh();
                var modules = proc.Modules.Cast<ProcessModule>()
                    .Select(m => m.ModuleName)
                    .Where(n => n is not null && (
                        n.Contains("coreclr", StringComparison.OrdinalIgnoreCase) ||
                        n.Contains("hostfxr", StringComparison.OrdinalIgnoreCase) ||
                        n.Contains("ETABS", StringComparison.OrdinalIgnoreCase) ||
                        n.Contains("combase", StringComparison.OrdinalIgnoreCase)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                payload = new
                {
                    apartmentState = apt.ToString(),
                    helperRuntimeType = helper.GetType().FullName,
                    workingSetBytes = proc.WorkingSet64,
                    privateMemoryBytes = proc.PrivateMemorySize64,
                    relevantModules = modules
                };
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new InvalidOperationException("STA helper instantiation failed.", failure);
        }
        return payload!;
    }));

    totalSw.Stop();
    return new ValidationReport(
        Mode: "offline-check",
        TimestampUtc: DateTimeOffset.UtcNow.ToString("O"),
        RuntimeVersion: RuntimeInformation.FrameworkDescription,
        TotalElapsedMs: totalSw.ElapsedMilliseconds,
        AllPassed: steps.All(s => s.Passed),
        Steps: steps);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static async Task<ValidationReport> RunLiveValidationAsync(bool attachOnly)
{
    var totalSw = Stopwatch.StartNew();
    var steps = new List<StepResult>();
    var tempDir = Path.Combine(Path.GetTempPath(), $"etabs-net10-validation-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    var modelPath = Path.Combine(tempDir, "net10_cantilever_check.edb");

    var prePids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();

    // Step 1: Verify .NET 10 runtime & EtabsAssemblyResolver
    steps.Add(Measure("runtime_and_assembly_load", () =>
    {
        var asm = typeof(cHelper).Assembly;
        return new
        {
            framework = RuntimeInformation.FrameworkDescription,
            etabsAssembly = asm.FullName,
            etabsAssemblyLocation = asm.Location,
            preExistingEtabsPids = prePids
        };
    }));

    // Step 2: Production EtabsGateway lifecycle smoke (Attach or Start + Heartbeat + Dispose)
    await using (var gateway = new EtabsGateway())
    {
        var gw = gateway;
        steps.Add(await MeasureAsync("gateway_connect_and_heartbeat", async () =>
        {
            var conn = attachOnly
                ? await gw.AttachAsync()
                : await gw.StartAsync();
            var heartbeat = await gw.HeartbeatAsync();
            if (!heartbeat)
            {
                throw new InvalidOperationException("EtabsGateway.HeartbeatAsync returned false.");
            }
            var pids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
            return new
            {
                attachOnly,
                version = conn.Version,
                modelPath = conn.ModelPath,
                heartbeat,
                etabsPids = pids
            };
        }));

        if (!attachOnly)
        {
            steps.Add(await MeasureAsync("gateway_close_started_instance", async () =>
            {
                await gw.CloseAsync(save: false);
                var deadline = Environment.TickCount64 + 15_000;
                while (Environment.TickCount64 < deadline)
                {
                    var current = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                    if (current.SequenceEqual(prePids))
                    {
                        break;
                    }
                    await Task.Delay(250);
                }
                var postPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                return new
                {
                    prePids,
                    postPids,
                    orphanedProcesses = postPids.Except(prePids).ToArray()
                };
            }));
        }
    }

    // Step 3: Full STA COM end-to-end (startup -> model create/save/reopen -> analysis -> concrete design -> result extraction -> safe disposal)
    if (!attachOnly)
    {
        var staSteps = RunFullStaLifecycle(modelPath, prePids);
        steps.AddRange(staSteps);
    }

    try
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
    catch
    {
        // Best-effort temp cleanup
    }

    totalSw.Stop();
    return new ValidationReport(
        Mode: attachOnly ? "live-attach" : "live-full",
        TimestampUtc: DateTimeOffset.UtcNow.ToString("O"),
        RuntimeVersion: RuntimeInformation.FrameworkDescription,
        TotalElapsedMs: totalSw.ElapsedMilliseconds,
        AllPassed: steps.All(s => s.Passed),
        Steps: steps);
}

static List<StepResult> RunFullStaLifecycle(string modelPath, int[] prePids)
{
    var results = new List<StepResult>();
    var thread = new Thread(() =>
    {
        cOAPI? api = null;
        cSapModel? model = null;
        var started = false;
        try
        {
            results.Add(Measure("sta_startup_and_version", () =>
            {
                var apt = Thread.CurrentThread.GetApartmentState();
                if (apt != ApartmentState.STA)
                {
                    throw new InvalidOperationException($"Expected STA, got {apt}.");
                }
                cHelper helper = new Helper();
                api = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject")
                    ?? throw new InvalidOperationException("CreateObjectProgID returned null.");
                RequireZero("ApplicationStart", api.ApplicationStart());
                started = true;
                model = api.SapModel ?? throw new InvalidOperationException("SapModel returned null.");
                string version = string.Empty;
                double versionNumber = 0;
                RequireZero("GetVersion", model.GetVersion(ref version, ref versionNumber));
                var livePids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                return new { apartment = apt.ToString(), version, versionNumber, livePids };
            }));

            string beamName = string.Empty;
            string supportJoint = string.Empty;
            string tipJoint = string.Empty;

            results.Add(Measure("model_create_save_and_reopen", () =>
            {
                RequireZero("InitializeNewModel", model!.InitializeNewModel(eUnits.kN_m_C));
                RequireZero("File.NewBlank", model.File.NewBlank());
                RequireZero("PropMaterial.SetMaterial", model.PropMaterial.SetMaterial("CONC30", eMatType.Concrete));
                RequireZero("PropMaterial.SetMPIsotropic", model.PropMaterial.SetMPIsotropic("CONC30", 30_000_000, 0.2, 0.00001));
                RequireZero("PropMaterial.SetOConcrete_1", model.PropMaterial.SetOConcrete_1("CONC30", 30_000, false, 0, 1, 2, 0.002, 0.005, -0.1));
                RequireZero("PropFrame.SetRectangle", model.PropFrame.SetRectangle("B300x500", "CONC30", 0.5, 0.3));
                RequireZero("PropFrame.SetRebarBeam", model.PropFrame.SetRebarBeam("B300x500", "A615Gr60", "A615Gr60", 0.04, 0.04, 0, 0, 0, 0));

                RequireZero("FrameObj.AddByCoord", model.FrameObj.AddByCoord(0, 0, 3, 4, 0, 3, ref beamName, "B300x500", "B1"));
                RequireZero("FrameObj.GetPoints", model.FrameObj.GetPoints(beamName, ref supportJoint, ref tipJoint));
                bool[] fixedRestraint = [true, true, true, true, true, true];
                RequireZero("PointObj.SetRestraint", model.PointObj.SetRestraint(supportJoint, ref fixedRestraint));
                RequireZero("FrameObj.SetLoadDistributed", model.FrameObj.SetLoadDistributed(beamName, "Dead", 1, 10, 0, 1, 10.0, 10.0, "Global", true, true));

                RequireZero("File.Save", model.File.Save(modelPath));
                RequireZero("File.OpenFile", model.File.OpenFile(modelPath));
                return new { modelPath, beamName, supportJoint, tipJoint, fileExists = File.Exists(modelPath) };
            }));

            results.Add(Measure("run_analysis", () =>
            {
                RequireZero("Analyze.RunAnalysis", model!.Analyze.RunAnalysis());
                return new { modelIsLocked = model.GetModelIsLocked() };
            }));

            results.Add(Measure("run_concrete_design", () =>
            {
                var rc = model!.DesignConcrete.StartDesign();
                int numItems = 0;
                string[] frameNames = [];
                double[] location = [];
                string[] topCombo = [];
                double[] topArea = [];
                string[] botCombo = [];
                double[] botArea = [];
                string[] vMajorCombo = [];
                double[] vMajorArea = [];
                string[] tLongCombo = [];
                double[] tLongArea = [];
                string[] tTransCombo = [];
                double[] tTransArea = [];
                string[] errSummary = [];
                string[] warnSummary = [];
                var sumRc = model.DesignConcrete.GetSummaryResultsBeam(
                    beamName,
                    ref numItems,
                    ref frameNames,
                    ref location,
                    ref topCombo,
                    ref topArea,
                    ref botCombo,
                    ref botArea,
                    ref vMajorCombo,
                    ref vMajorArea,
                    ref tLongCombo,
                    ref tLongArea,
                    ref tTransCombo,
                    ref tTransArea,
                    ref errSummary,
                    ref warnSummary);
                return new { startDesignRc = rc, summaryRc = sumRc, summaryStations = numItems };
            }));

            results.Add(Measure("extract_results", () =>
            {
                RequireZero("Results.Setup.DeselectAllCasesAndCombosForOutput", model!.Results.Setup.DeselectAllCasesAndCombosForOutput());
                RequireZero("Results.Setup.SetCaseSelectedForOutput", model.Results.Setup.SetCaseSelectedForOutput("Dead", true));

                int nDisp = 0;
                string[] obj = [], elm = [], loadCase = [], stepType = [];
                double[] stepNum = [], u1 = [], u2 = [], u3 = [], r1 = [], r2 = [], r3 = [];
                RequireZero("Results.JointDispl", model.Results.JointDispl(
                    tipJoint, eItemTypeElm.ObjectElm,
                    ref nDisp, ref obj, ref elm, ref loadCase, ref stepType, ref stepNum,
                    ref u1, ref u2, ref u3, ref r1, ref r2, ref r3));

                int nForce = 0;
                string[] fObj = [], fElm = [], fCase = [], fStepType = [];
                double[] fObjSta = [], fElmSta = [], fStepNum = [], p = [], v2 = [], v3 = [], t = [], m2 = [], m3 = [];
                RequireZero("Results.FrameForce", model.Results.FrameForce(
                    beamName, eItemTypeElm.ObjectElm,
                    ref nForce, ref fObj, ref fObjSta, ref fElm, ref fElmSta, ref fCase, ref fStepType, ref fStepNum,
                    ref p, ref v2, ref v3, ref t, ref m2, ref m3));

                if (nDisp == 0 || nForce == 0)
                {
                    throw new InvalidOperationException($"Expected non-zero result rows; got nDisp={nDisp}, nForce={nForce}.");
                }

                return new
                {
                    tipJoint,
                    jointDispRows = nDisp,
                    tipU3Meters = u3[0],
                    frameForceRows = nForce,
                    maxAbsV2kN = v2.Select(Math.Abs).Max(),
                    maxAbsM3kNm = m3.Select(Math.Abs).Max()
                };
            }));
        }
        finally
        {
            results.Add(Measure("safe_com_disposal", () =>
            {
                int? exitRc = null;
                if (started && api is not null)
                {
                    exitRc = api.ApplicationExit(false);
                }
                if (OperatingSystem.IsWindows())
                {
                    if (model is not null && Marshal.IsComObject(model))
                    {
                        Marshal.FinalReleaseComObject(model);
                    }
                    if (api is not null && Marshal.IsComObject(api))
                    {
                        Marshal.FinalReleaseComObject(api);
                    }
                }
                model = null;
                api = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();

                var deadline = Environment.TickCount64 + 15_000;
                while (Environment.TickCount64 < deadline)
                {
                    var current = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                    if (current.SequenceEqual(prePids))
                    {
                        break;
                    }
                    Thread.Sleep(250);
                }
                var postPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                var orphaned = postPids.Except(prePids).ToArray();
                if (orphaned.Length > 0)
                {
                    throw new InvalidOperationException($"Orphaned ETABS processes after disposal: {string.Join(", ", orphaned)}");
                }
                return new { applicationExitRc = exitRc, prePids, postPids, orphanedCount = orphaned.Length };
            }));
        }
    })
    {
        IsBackground = false,
        Name = "DotNet10-Live-COM-Validator-STA"
    };
    if (OperatingSystem.IsWindows())
    {
        thread.SetApartmentState(ApartmentState.STA);
    }
    thread.Start();
    thread.Join();
    return results;
}

[MethodImpl(MethodImplOptions.NoInlining)]
static ValidationReport RunServeRustProbe(string rustExePath)
{
    var totalSw = Stopwatch.StartNew();
    var steps = new List<StepResult>();
    var prePids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();

    var thread = new Thread(() =>
    {
        cOAPI? api = null;
        cSapModel? model = null;
        int dedicatedPid = -1;
        var started = false;
        try
        {
            steps.Add(Measure("spawn_dedicated_etabs_fixture", () =>
            {
                cHelper helper = new Helper();
                api = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject")
                    ?? throw new InvalidOperationException("CreateObjectProgID returned null.");
                RequireZero("ApplicationStart", api.ApplicationStart());
                started = true;

                var postPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                var newPids = postPids.Except(prePids).ToArray();
                if (newPids.Length != 1)
                {
                    throw new InvalidOperationException($"Expected 1 new ETABS PID, found [{string.Join(",", newPids)}].");
                }
                dedicatedPid = newPids[0];

                model = api.SapModel ?? throw new InvalidOperationException("SapModel returned null.");
                RequireZero("InitializeNewModel", model.InitializeNewModel(eUnits.kN_m_C));
                RequireZero("File.NewBlank", model.File.NewBlank());
                string c1 = string.Empty, b1 = string.Empty;
                RequireZero("FrameObj.AddByCoord(C1)", model.FrameObj.AddByCoord(0, 0, 0, 0, 0, 3, ref c1, "Default", "C1"));
                RequireZero("FrameObj.AddByCoord(B1)", model.FrameObj.AddByCoord(0, 0, 3, 4, 0, 3, ref b1, "Default", "B1"));

                string ver = string.Empty;
                double verNum = 0;
                RequireZero("GetVersion", model.GetVersion(ref ver, ref verNum));
                var units = (int)model.GetPresentUnits();
                int nStories = 0; string[] stories = [];
                RequireZero("Story.GetNameList", model.Story.GetNameList(ref nStories, ref stories));
                int nFrames = 0; string[] frames = [];
                RequireZero("FrameObj.GetNameList", model.FrameObj.GetNameList(ref nFrames, ref frames));
                int nCases = 0; string[] cases = [];
                RequireZero("LoadCases.GetNameList", model.LoadCases.GetNameList(ref nCases, ref cases));

                return new
                {
                    prePids,
                    dedicatedPid,
                    csharpGroundTruth = new
                    {
                        etabsVersion = ver,
                        etabsVersionNumber = verNum,
                        presentUnitsCode = units,
                        storyCount = nStories,
                        stories,
                        frameCount = nFrames,
                        frames,
                        loadCaseCount = nCases,
                        loadCases = cases
                    }
                };
            }));

            steps.Add(Measure("run_rust_live_probe_by_pid", () =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = rustExePath,
                    Arguments = $"--live --mode helper --pid {dedicatedPid}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start rust-etabs-com-probe.");
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(60_000);
                object? parsed = null;
                try { parsed = JsonSerializer.Deserialize<JsonElement>(stdout); } catch { }
                if (proc.ExitCode != 0)
                {
                    throw new InvalidOperationException($"rust-etabs-com-probe exited {proc.ExitCode}. stdout={stdout} stderr={stderr}");
                }
                return new { exitCode = proc.ExitCode, rustReport = parsed ?? (object)stdout, stderr };
            }));
        }
        finally
        {
            steps.Add(Measure("close_dedicated_etabs_fixture", () =>
            {
                int? exitRc = null;
                if (started && api is not null)
                {
                    exitRc = api.ApplicationExit(false);
                }
                if (OperatingSystem.IsWindows())
                {
                    if (model is not null && Marshal.IsComObject(model)) Marshal.FinalReleaseComObject(model);
                    if (api is not null && Marshal.IsComObject(api)) Marshal.FinalReleaseComObject(api);
                }
                model = null;
                api = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();

                var deadline = Environment.TickCount64 + 15_000;
                while (Environment.TickCount64 < deadline)
                {
                    var cur = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                    if (cur.SequenceEqual(prePids)) break;
                    Thread.Sleep(250);
                }
                var postPids = Process.GetProcessesByName("ETABS").Select(p => p.Id).OrderBy(id => id).ToArray();
                return new { exitRc, prePids, postPids, orphaned = postPids.Except(prePids).ToArray() };
            }));
        }
    })
    {
        IsBackground = false,
        Name = "Serve-Rust-Probe-STA"
    };
    if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();

    totalSw.Stop();
    return new ValidationReport(
        Mode: "serve-rust-probe",
        TimestampUtc: DateTimeOffset.UtcNow.ToString("O"),
        RuntimeVersion: RuntimeInformation.FrameworkDescription,
        TotalElapsedMs: totalSw.ElapsedMilliseconds,
        AllPassed: steps.All(s => s.Passed),
        Steps: steps);
}

static void RequireZero(string op, int rc)
{
    if (rc != 0)
    {
        throw new InvalidOperationException($"{op} returned non-zero ETABS code {rc}.");
    }
}

static StepResult Measure(string name, Func<object> action)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var data = action();
        sw.Stop();
        return new StepResult(name, true, sw.ElapsedMilliseconds, data, null);
    }
    catch (Exception ex)
    {
        sw.Stop();
        return new StepResult(name, false, sw.ElapsedMilliseconds, null, ex.ToString());
    }
}

static async Task<StepResult> MeasureAsync(string name, Func<Task<object>> action)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var data = await action();
        sw.Stop();
        return new StepResult(name, true, sw.ElapsedMilliseconds, data, null);
    }
    catch (Exception ex)
    {
        sw.Stop();
        return new StepResult(name, false, sw.ElapsedMilliseconds, null, ex.ToString());
    }
}

sealed record StepResult(string Name, bool Passed, long ElapsedMs, object? Details, string? Error);
sealed record ValidationReport(string Mode, string TimestampUtc, string RuntimeVersion, long TotalElapsedMs, bool AllPassed, List<StepResult> Steps);
