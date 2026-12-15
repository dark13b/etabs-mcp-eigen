using ETABSv1;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway
{
    public Task<IReadOnlyList<NamedTypeInfo>> ReadMaterialsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadMaterialsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<FrameSectionInfo>> ReadFrameSectionsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<FrameSectionInfo>>(ReadFrameSectionsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadAreaSectionsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadAreaSectionsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadLinkPropertiesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadLinkPropertiesCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<LoadPatternInfo>> ReadLoadPatternsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<LoadPatternInfo>>(ReadLoadPatternsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCasesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadLoadCasesCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCombinationsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadLoadCombinationsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadGroupsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadGroupsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<DiaphragmInfo>> ReadDiaphragmsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<DiaphragmInfo>>(ReadDiaphragmsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadPierLabelsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadPierLabelsCore, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<NamedTypeInfo>> ReadSpandrelLabelsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<NamedTypeInfo>>(ReadSpandrelLabelsCore, isFullSnapshot: false, cancellationToken);

    private static List<NamedTypeInfo> ReadMaterialsCore(cSapModel model)
    {
        var materials = new List<NamedTypeInfo>();
        foreach (var materialType in Enum.GetValues<eMatType>())
        {
            var materialCount = 0;
            string[] materialNames = [];
            RequireSuccess("PropMaterial.GetNameList", model.PropMaterial.GetNameList(ref materialCount, ref materialNames, materialType));
            foreach (var materialName in materialNames.Take(materialCount))
            {
                eMatType actualType = default;
                var subtype = 0;
                RequireSuccess("PropMaterial.GetTypeOAPI", model.PropMaterial.GetTypeOAPI(materialName, ref actualType, ref subtype));
                materials.Add(new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(materialName), actualType.ToString(), subtype));
            }
        }

        return materials;
    }

    private static List<FrameSectionInfo> ReadFrameSectionsCore(cSapModel model)
    {
        var frameSections = new List<FrameSectionInfo>();
        foreach (var frameType in Enum.GetValues<eFramePropType>())
        {
            var sectionCount = 0;
            string[] sectionNames = [];
            RequireSuccess("PropFrame.GetNameList", model.PropFrame.GetNameList(ref sectionCount, ref sectionNames, frameType));
            frameSections.AddRange(sectionNames.Take(sectionCount).Select(name =>
                new FrameSectionInfo(ModelTextSanitizer.PreserveIdentifier(name), frameType.ToString())));
        }

        return frameSections;
    }

    private static List<NamedTypeInfo> ReadAreaSectionsCore(cSapModel model)
    {
        var areaSections = new List<NamedTypeInfo>();
        var areaSectionCount = 0;
        string[] areaSectionNames = [];
        RequireSuccess("PropArea.GetNameList", model.PropArea.GetNameList(ref areaSectionCount, ref areaSectionNames, 0));
        foreach (var areaSectionName in areaSectionNames.Take(areaSectionCount))
        {
            var slabType = eSlabType.Slab;
            var shellType = eShellType.ShellThin;
            var material = string.Empty;
            var thickness = 0d;
            var color = 0;
            var notes = string.Empty;
            var guid = string.Empty;
            var slabResult = model.PropArea.GetSlab(areaSectionName, ref slabType, ref shellType, ref material, ref thickness, ref color, ref notes, ref guid);
            var type = slabResult == 0 ? "Floor" : "Unknown";
            var orientation = 0;
            if (slabResult != 0)
            {
                var wallType = eWallPropType.Specified;
                var wallResult = model.PropArea.GetWall(areaSectionName, ref wallType, ref shellType, ref material, ref thickness, ref color, ref notes, ref guid);
                if (wallResult == 0) type = "Wall";
                RequireSuccess("PropArea.GetTypeOAPI", model.PropArea.GetTypeOAPI(areaSectionName, ref orientation));
            }

            areaSections.Add(new NamedTypeInfo(
                ModelTextSanitizer.PreserveIdentifier(areaSectionName),
                type,
                orientation));
        }

        return areaSections;
    }

    private static List<NamedTypeInfo> ReadLinkPropertiesCore(cSapModel model)
    {
        var linkProperties = new List<NamedTypeInfo>();
        foreach (var requestedType in Enum.GetValues<eLinkPropType>())
        {
            var linkPropertyCount = 0;
            string[] linkPropertyNames = [];
            RequireSuccess("PropLink.GetNameList", model.PropLink.GetNameList(ref linkPropertyCount, ref linkPropertyNames, requestedType));
            foreach (var linkPropertyName in linkPropertyNames.Take(linkPropertyCount))
            {
                eLinkPropType actualType = default;
                RequireSuccess("PropLink.GetTypeOAPI", model.PropLink.GetTypeOAPI(linkPropertyName, ref actualType));
                linkProperties.Add(new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(linkPropertyName), actualType.ToString(), (int)actualType));
            }
        }

        return linkProperties;
    }

    private static List<LoadPatternInfo> ReadLoadPatternsCore(cSapModel model)
    {
        var patternCount = 0;
        string[] patternNames = [];
        RequireSuccess("LoadPatterns.GetNameList", model.LoadPatterns.GetNameList(ref patternCount, ref patternNames));
        var loadPatterns = new List<LoadPatternInfo>(patternCount);
        foreach (var patternName in patternNames.Take(patternCount))
        {
            eLoadPatternType patternType = default;
            RequireSuccess("LoadPatterns.GetLoadType", model.LoadPatterns.GetLoadType(patternName, ref patternType));
            var patternTypeName = patternType.ToString();
            loadPatterns.Add(new LoadPatternInfo(
                ModelTextSanitizer.PreserveIdentifier(patternName),
                patternTypeName,
                ReadAutoLateral(model, patternName, patternTypeName)));
        }

        return loadPatterns;
    }

    private static List<NamedTypeInfo> ReadLoadCasesCore(cSapModel model)
    {
        var loadCases = new List<NamedTypeInfo>();
        foreach (var requestedType in Enum.GetValues<eLoadCaseType>())
        {
            var caseCount = 0;
            string[] caseNames = [];
            RequireSuccess("LoadCases.GetNameList", model.LoadCases.GetNameList(ref caseCount, ref caseNames, requestedType));
            foreach (var caseName in caseNames.Take(caseCount))
            {
                eLoadCaseType actualType = default;
                var subtype = 0;
                RequireSuccess("LoadCases.GetTypeOAPI", model.LoadCases.GetTypeOAPI(caseName, ref actualType, ref subtype));
                loadCases.Add(new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(caseName), actualType.ToString(), subtype));
            }
        }

        return loadCases;
    }

    private static List<NamedTypeInfo> ReadLoadCombinationsCore(cSapModel model)
    {
        var combinationCount = 0;
        string[] combinationNames = [];
        RequireSuccess("RespCombo.GetNameList", model.RespCombo.GetNameList(ref combinationCount, ref combinationNames));
        var loadCombinations = new List<NamedTypeInfo>(combinationCount);
        foreach (var combinationName in combinationNames.Take(combinationCount))
        {
            var combinationType = 0;
            RequireSuccess("RespCombo.GetTypeOAPI", model.RespCombo.GetTypeOAPI(combinationName, ref combinationType));
            loadCombinations.Add(new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(combinationName), MapCombinationType(combinationType), combinationType));
        }

        return loadCombinations;
    }

    private static NamedTypeInfo[] ReadGroupsCore(cSapModel model) =>
        ReadNames(model.GroupDef.GetNameList, "GroupDef.GetNameList")
            .Select(name => new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(name), "Group"))
            .ToArray();

    private static List<DiaphragmInfo> ReadDiaphragmsCore(cSapModel model)
    {
        var diaphragmNames = ReadNames(model.Diaphragm.GetNameList, "Diaphragm.GetNameList");
        var diaphragms = new List<DiaphragmInfo>(diaphragmNames.Length);
        foreach (var diaphragmName in diaphragmNames)
        {
            var semiRigid = false;
            RequireSuccess("Diaphragm.GetDiaphragm", model.Diaphragm.GetDiaphragm(diaphragmName, ref semiRigid));
            diaphragms.Add(new DiaphragmInfo(ModelTextSanitizer.PreserveIdentifier(diaphragmName), semiRigid));
        }

        return diaphragms;
    }

    private static NamedTypeInfo[] ReadPierLabelsCore(cSapModel model) =>
        ReadNames(model.PierLabel.GetNameList, "PierLabel.GetNameList")
            .Select(name => new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(name), "Pier"))
            .ToArray();

    private static NamedTypeInfo[] ReadSpandrelLabelsCore(cSapModel model)
    {
        var spandrelCount = 0;
        string[] spandrelNames = [];
        bool[] isMultiStory = [];
        RequireSuccess("SpandrelLabel.GetNameList", model.SpandrelLabel.GetNameList(ref spandrelCount, ref spandrelNames, ref isMultiStory));
        return spandrelNames.Take(spandrelCount)
            .Select((name, index) => new NamedTypeInfo(ModelTextSanitizer.PreserveIdentifier(name), isMultiStory.ElementAtOrDefault(index) ? "MultiStory" : "SingleStory"))
            .ToArray();
    }
}
