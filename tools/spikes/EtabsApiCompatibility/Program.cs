using System.Reflection;
using ETABSv1;

var requiredFiles = new Dictionary<string, string>
{
    ["ETABS executable"] = @"C:\Program Files\Computers and Structures\ETABS 22\ETABS.exe",
    ["ETABS API assembly"] = @"C:\Program Files\Computers and Structures\ETABS 22\ETABSv1.dll",
    [".NET 10 SDK"] = @"C:\Program Files\dotnet\sdk\10.0.402"
};

Console.WriteLine($"Runtime: {Environment.Version}");
var architecture = Environment.Is64BitProcess ? "x64" : "x86";
Console.WriteLine($"Process architecture: {architecture}");

foreach (var (name, path) in requiredFiles)
{
    var exists = File.Exists(path) || Directory.Exists(path);
    Console.WriteLine($"{name}: {(exists ? "FOUND" : "MISSING")} — {path}");
}

var assemblyPath = requiredFiles["ETABS API assembly"];
if (File.Exists(assemblyPath))
{
    var assemblyName = AssemblyName.GetAssemblyName(assemblyPath);
    Console.WriteLine($"ETABS API assembly: {assemblyName.FullName}");
}

if (args.Contains("--threading", StringComparer.OrdinalIgnoreCase))
{
    RunApartmentProbe(ApartmentState.MTA);
    RunApartmentProbe(ApartmentState.STA);
    Console.WriteLine("Read-only apartment matrix: PASS");
    return;
}

if (args.Contains("--watchdog", StringComparer.OrdinalIgnoreCase))
{
    RunWatchdogProbe(TimeSpan.FromSeconds(10));
    return;
}

if (args.Contains("--prop-area", StringComparer.OrdinalIgnoreCase))
{
    RunPropAreaProbe();
    return;
}

if (args.Contains("--attach", StringComparer.OrdinalIgnoreCase))
{
    cHelper attachHelper = new Helper();
    var attachedEtabs = attachHelper.GetObject("CSI.ETABS.API.ETABSObject")
        ?? throw new InvalidOperationException("No running ETABS API object was available to attach.");
    var attachedModel = attachedEtabs.SapModel
        ?? throw new InvalidOperationException("Attached ETABS instance returned no SapModel object.");

    string attachedVersion = string.Empty;
    double attachedVersionNumber = 0;
    RequireSuccess("Attached GetVersion", attachedModel.GetVersion(ref attachedVersion, ref attachedVersionNumber));
    Console.WriteLine($"Attached ETABS version: {attachedVersion} ({attachedVersionNumber})");
    Console.WriteLine($"Attached model file: {attachedModel.GetModelFilename(true)}");
    Console.WriteLine($"Attached model locked: {attachedModel.GetModelIsLocked()}");
    Console.WriteLine("Read-only attach probe: PASS (attached application left open)");
    return;
}

var artifactDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "phase0"));
Directory.CreateDirectory(artifactDirectory);
var modelPath = Path.Combine(artifactDirectory, "blank-model.edb");

cOAPI? etabs = null;
var startedBySpike = false;

try
{
    cHelper helper = new Helper();
    etabs = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject")
        ?? throw new InvalidOperationException("ETABS helper returned no API object.");

    RequireSuccess("ApplicationStart", etabs.ApplicationStart());
    startedBySpike = true;

    var sapModel = etabs.SapModel
        ?? throw new InvalidOperationException("ETABS returned no SapModel object.");

    string version = string.Empty;
    double versionNumber = 0;
    RequireSuccess("GetVersion", sapModel.GetVersion(ref version, ref versionNumber));
    Console.WriteLine($"ETABS API version: {version} ({versionNumber})");

    RequireSuccess("InitializeNewModel", sapModel.InitializeNewModel(eUnits.kN_m_C));
    RequireSuccess("File.NewBlank", sapModel.File.NewBlank());
    RequireSuccess("File.Save", sapModel.File.Save(modelPath));

    if (!File.Exists(modelPath))
    {
        throw new InvalidOperationException($"ETABS reported success but did not create {modelPath}.");
    }

    Console.WriteLine($"Blank model saved: {modelPath}");
    Console.WriteLine("API start/model/save round-trip: PASS");
}
finally
{
    if (startedBySpike && etabs is not null)
    {
        var exitCode = etabs.ApplicationExit(false);
        Console.WriteLine($"ApplicationExit return code: {exitCode}");
    }
}

static void RequireSuccess(string operation, int returnCode)
{
    Console.WriteLine($"{operation} return code: {returnCode}");
    if (returnCode != 0)
    {
        throw new InvalidOperationException($"{operation} failed with ETABS return code {returnCode}.");
    }
}

static void RunApartmentProbe(ApartmentState apartmentState)
{
    if (!OperatingSystem.IsWindows())
    {
        throw new PlatformNotSupportedException("ETABS COM apartment probes require Windows.");
    }

    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            cHelper helper = new Helper();
            var etabs = helper.GetObject("CSI.ETABS.API.ETABSObject")
                ?? throw new InvalidOperationException("No running ETABS API object was available to attach.");
            var model = etabs.SapModel
                ?? throw new InvalidOperationException("Attached ETABS instance returned no SapModel object.");
            string version = string.Empty;
            double versionNumber = 0;
            RequireSuccess($"{apartmentState} GetVersion", model.GetVersion(ref version, ref versionNumber));
            Console.WriteLine($"{apartmentState} attached model: {model.GetModelFilename(true)}");
        }
        catch (Exception exception)
        {
            failure = exception;
        }
    });

    thread.SetApartmentState(apartmentState);
    thread.Start();
    if (!thread.Join(TimeSpan.FromSeconds(30)))
    {
        throw new TimeoutException($"{apartmentState} ETABS probe exceeded 30 seconds.");
    }

    if (failure is not null)
    {
        throw new InvalidOperationException($"{apartmentState} ETABS probe failed.", failure);
    }
}

static void RunWatchdogProbe(TimeSpan timeout)
{
    Exception? failure = null;
    var completed = new ManualResetEventSlim();
    var thread = new Thread(() =>
    {
        try
        {
            cHelper helper = new Helper();
            var etabs = helper.GetObject("CSI.ETABS.API.ETABSObject")
                ?? throw new InvalidOperationException("No running ETABS API object was available to attach.");
            string version = string.Empty;
            double versionNumber = 0;
            RequireSuccess("Watchdog GetVersion", etabs.SapModel.GetVersion(ref version, ref versionNumber));
            Console.WriteLine($"Watchdog call returned ETABS {version}.");

            var storyCount = 0;
            string[] storyNames = [];
            double[] storyElevations = [];
            double[] storyHeights = [];
            bool[] isMasterStory = [];
            string[] similarToStory = [];
            bool[] spliceAbove = [];
            double[] spliceHeight = [];
            RequireSuccess(
                "Watchdog GetStories",
                etabs.SapModel.Story.GetStories(
                    ref storyCount,
                    ref storyNames,
                    ref storyElevations,
                    ref storyHeights,
                    ref isMasterStory,
                    ref similarToStory,
                    ref spliceAbove,
                    ref spliceHeight));
            Console.WriteLine($"Watchdog model read returned {storyCount} stories.");
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            completed.Set();
        }
    }) { IsBackground = true };

    thread.Start();
    if (!completed.Wait(timeout))
    {
        throw new TimeoutException($"ETABS API call exceeded watchdog limit of {timeout.TotalSeconds:0} seconds.");
    }

    if (failure is not null)
    {
        throw new InvalidOperationException("ETABS watchdog probe failed.", failure);
    }

    Console.WriteLine("Watchdog baseline: PASS");
}

static void RunPropAreaProbe()
{
    cOAPI? etabs = null;
    var observations = new List<string>();
    try
    {
        cHelper helper = new Helper();
        etabs = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject");
        RequireSuccess("PropArea ApplicationStart", etabs.ApplicationStart());
        var model = etabs.SapModel;
        RequireSuccess("PropArea InitializeNewModel", model.InitializeNewModel(eUnits.kN_m_C));
        RequireSuccess("PropArea NewBlank", model.File.NewBlank());
        RequireSuccess("PropArea SetMaterial", model.PropMaterial.SetMaterial("PROBE_CONCRETE", eMatType.Concrete));
        RequireSuccess("PropArea SetMPIsotropic", model.PropMaterial.SetMPIsotropic("PROBE_CONCRETE", 30_000_000, 0.2, 1e-5));
        RequireSuccess("PropArea SetSlab", model.PropArea.SetSlab("PROBE_SLAB", eSlabType.Slab, eShellType.ShellThin, "PROBE_CONCRETE", 0.15, -1, string.Empty, string.Empty));
        RequireSuccess("PropArea SetWall", model.PropArea.SetWall("PROBE_WALL", eWallPropType.Specified, eShellType.ShellThin, "PROBE_CONCRETE", 0.20, -1, string.Empty, string.Empty));
        foreach (var filter in Enumerable.Range(0, 8))
        {
            var count = 0;
            string[] names = [];
            var code = model.PropArea.GetNameList(ref count, ref names, filter);
            observations.Add($"PropArea.GetNameList({filter}): rc={code}, count={count}, names=[{string.Join(',', names.Take(count))}]");
        }
        foreach (var name in new[] { "PROBE_SLAB", "PROBE_WALL" })
        {
            var orientation = 0;
            observations.Add($"PropArea.GetTypeOAPI({name}): rc={model.PropArea.GetTypeOAPI(name, ref orientation)}, orientation={orientation}");
        }
    }
    finally
    {
        if (etabs is not null) etabs.ApplicationExit(false);
        var artifact = Path.Combine(AppContext.BaseDirectory, "prop-area-probe.txt");
        File.WriteAllLines(artifact, observations);
    }
}
