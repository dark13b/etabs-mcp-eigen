using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Units;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway
{
    public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var file = ReadFileInfoCore(model);
            var counts = ReadCountsCore(model);
            return new ModelLightProbe(
                file.Path,
                file.IsLocked,
                file.SizeBytes,
                file.LastModifiedUtc,
                counts);
        }, isFullSnapshot: false, cancellationToken);

    public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(ReadFileInfoCore, isFullSnapshot: false, cancellationToken);

    public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            ReadPresentUnitsAll(model, out var force, out var length, out var temperature);
            return new PresentUnitSystem(MapForce(force), MapLengthSymbol(length), MapTemperature(temperature));
        }, isFullSnapshot: false, cancellationToken);

    public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(ReadCountsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<StoryInfo>>(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            return ReadStoriesCore(model, MapLength(length));
        }, isFullSnapshot: false, cancellationToken);

    public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(ReadMassSourceCore, isFullSnapshot: false, cancellationToken);

    public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(ReadDesignPreferencesCore, isFullSnapshot: false, cancellationToken);

    private static void ReadPresentUnitsAll(cSapModel model, out eForce force, out eLength length, out eTemperature temperature)
    {
        force = eForce.NotApplicable;
        length = eLength.NotApplicable;
        temperature = eTemperature.NotApplicable;
        RequireSuccess("GetPresentUnits_2", model.GetPresentUnits_2(ref force, ref length, ref temperature));
    }

    private static ModelFileInfo ReadFileInfoCore(cSapModel model)
    {
        var modelPath = model.GetModelFilename(true);
        var diskFile = File.Exists(modelPath) ? new System.IO.FileInfo(modelPath) : null;
        return new ModelFileInfo(
            modelPath,
            model.GetModelIsLocked(),
            diskFile?.Length,
            diskFile is null ? null : new DateTimeOffset(diskFile.LastWriteTimeUtc));
    }

    private static ModelObjectCounts ReadCountsCore(cSapModel model)
    {
        var storyCount = 0;
        string[] storyNames = [];
        RequireSuccess("Story.GetNameList", model.Story.GetNameList(ref storyCount, ref storyNames));
        return new ModelObjectCounts(
            storyCount,
            model.PointObj.Count(),
            model.FrameObj.Count(),
            model.AreaObj.Count());
    }

    private static StoryInfo[] ReadStoriesCore(cSapModel model, EngineeringUnit lengthUnit)
    {
        var baseElevation = 0.0;
        var storyCount = 0;
        string[] storyNames = [];
        double[] elevations = [];
        double[] heights = [];
        bool[] isMaster = [];
        string[] similarTo = [];
        bool[] spliceAbove = [];
        double[] spliceHeight = [];
        int[] colors = [];
        RequireSuccess("Story.GetStories_2", model.Story.GetStories_2(
            ref baseElevation,
            ref storyCount,
            ref storyNames,
            ref elevations,
            ref heights,
            ref isMaster,
            ref similarTo,
            ref spliceAbove,
            ref spliceHeight,
            ref colors));

        return MapStoriesFromGetStories2(
            baseElevation,
            storyCount,
            storyNames,
            elevations,
            heights,
            isMaster,
            similarTo,
            lengthUnit);
    }

    internal static StoryInfo[] MapStoriesFromGetStories2(
        double baseElevation,
        int storyCount,
        string[] storyNames,
        double[] elevations,
        double[] heights,
        bool[] isMaster,
        string[] similarTo,
        EngineeringUnit lengthUnit)
    {
        var safeCount = Math.Max(0, Math.Min(
            storyCount,
            Math.Min(
                storyNames?.Length ?? 0,
                Math.Min(
                    elevations?.Length ?? 0,
                    Math.Min(
                        heights?.Length ?? 0,
                        Math.Min(isMaster?.Length ?? 0, similarTo?.Length ?? 0))))));

        var hasBaseRow = safeCount > 0 && string.Equals(storyNames![0]?.Trim(), "Base", StringComparison.OrdinalIgnoreCase);
        var result = new List<StoryInfo>(safeCount + (hasBaseRow ? 0 : 1));
        if (!hasBaseRow)
        {
            result.Add(new StoryInfo(
                "Base",
                UnitConverter.ToCanonical(new Quantity(baseElevation, lengthUnit)),
                UnitConverter.ToCanonical(new Quantity(0.0, lengthUnit)),
                false,
                null));
        }

        for (var index = 0; index < safeCount; index++)
        {
            result.Add(new StoryInfo(
                ModelTextSanitizer.PreserveIdentifier(storyNames![index]),
                UnitConverter.ToCanonical(new Quantity(elevations![index], lengthUnit)),
                UnitConverter.ToCanonical(new Quantity(heights![index], lengthUnit)),
                isMaster![index],
                string.IsNullOrWhiteSpace(similarTo![index]) ? null : ModelTextSanitizer.PreserveIdentifier(similarTo[index])));
        }

        return result.ToArray();
    }

    private static MassSourceInfo ReadMassSourceCore(cSapModel model)
    {
        var includeElementSelfMass = false;
        var includeAdditionalMass = false;
        var includeLoadPatterns = false;
        var massPatternCount = 0;
        string[] massPatternNames = [];
        double[] massPatternMultipliers = [];
        RequireSuccess("PropMaterial.GetMassSource_1", model.PropMaterial.GetMassSource_1(
            ref includeElementSelfMass,
            ref includeAdditionalMass,
            ref includeLoadPatterns,
            ref massPatternCount,
            ref massPatternNames,
            ref massPatternMultipliers));
        return new MassSourceInfo(
            includeElementSelfMass,
            includeAdditionalMass,
            includeLoadPatterns,
            Enumerable.Range(0, massPatternCount).Select(index => new MassSourcePattern(
                ModelTextSanitizer.PreserveIdentifier(massPatternNames[index]),
                massPatternMultipliers[index])).ToArray());
    }

    private static DesignPreferencesInfo ReadDesignPreferencesCore(cSapModel model)
    {
        string concreteCode = string.Empty;
        string steelCode = string.Empty;
        string compositeBeamCode = string.Empty;
        string compositeColumnCode = string.Empty;
        RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref concreteCode));
        RequireSuccess("DesignSteel.GetCode", model.DesignSteel.GetCode(ref steelCode));
        RequireSuccess("DesignCompositeBeam.GetCode", model.DesignCompositeBeam.GetCode(ref compositeBeamCode));
        RequireSuccess("DesignCompositeColumn.GetCode", model.DesignCompositeColumn.GetCode(ref compositeColumnCode));
        return new DesignPreferencesInfo(
            ModelTextSanitizer.SanitizeDisplayText(concreteCode),
            ModelTextSanitizer.SanitizeDisplayText(steelCode),
            ModelTextSanitizer.SanitizeDisplayText(compositeBeamCode),
            ModelTextSanitizer.SanitizeDisplayText(compositeColumnCode));
    }
}
