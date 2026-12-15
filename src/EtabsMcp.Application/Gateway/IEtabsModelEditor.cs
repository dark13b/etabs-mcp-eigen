namespace EtabsMcp.Application.Gateway;

public sealed record ExistingLoadPatternSymbol(string Name, string Type, double SelfWeightMultiplier);

public sealed record ExistingDiaphragmSymbol(string Name, bool SemiRigid);

public sealed record ExistingSpandrelSymbol(string Name, bool IsMultiStory);

public sealed record ExistingModelSymbols(
    IReadOnlyList<ExistingLoadPatternSymbol> LoadPatterns,
    IReadOnlyList<string> LoadCases,
    IReadOnlyList<ExistingDiaphragmSymbol> Diaphragms,
    IReadOnlyList<string> PierLabels,
    IReadOnlyList<ExistingSpandrelSymbol> SpandrelLabels,
    IReadOnlyList<string> Materials,
    IReadOnlyList<string> FrameSections,
    IReadOnlyList<string> AreaSections,
    IReadOnlyList<string> LoadCombinations)
{
    public static ExistingModelSymbols Empty { get; } = new([], [], [], [], [], [], [], [], []);
}

public interface IEtabsModelEditor
{
    Task CreateModelAsync(string units, CancellationToken cancellationToken = default);
    Task<ExistingModelSymbols> ReadExistingModelSymbolsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ExistingModelSymbols.Empty);
    Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default);
    Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default);
    Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default);
    Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, string slabType, CancellationToken cancellationToken = default) =>
        AddSlabSectionAsync(name, material, thicknessMeters, shellType, cancellationToken);
    Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default);
    Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default);
    Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default);
    Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default);
    Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default);
    Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default);
    Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default);
    Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default);
    Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default);
    Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default);
    Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default);
    Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default);
    Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, bool addAnalysisCase, CancellationToken cancellationToken = default) =>
        AddLoadPatternAsync(name, type, selfWeightMultiplier, cancellationToken);
    Task UpdateLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) =>
        AddLoadPatternAsync(name, type, selfWeightMultiplier, cancellationToken);
    Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default);
    Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default);
    Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default);
    Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default);
    Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default);
    Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default);
    Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default);
    Task SaveAsAsync(string path, CancellationToken cancellationToken = default);
    Task SaveModelInPlaceAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-place save is not implemented by this editor.");

    // Phase VI: Single-STA-dispatch bulk authoring methods with exact per-item partial-failure attribution
    async Task<IReadOnlyList<string>> AddPointsBatchAsync(
        IReadOnlyList<(string Name, double XMeters, double YMeters, double ZMeters)> points,
        CancellationToken cancellationToken = default)
    {
        var created = new List<string>(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            try
            {
                created.Add(await AddPointAsync(p.Name, p.XMeters, p.YMeters, p.ZMeters, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                throw new BatchPartialMutationException(i, created, ex);
            }
        }

        return created;
    }

    async Task<IReadOnlyList<string>> AddFramesBatchAsync(
        IReadOnlyList<(string Name, string StartPoint, string EndPoint, string Section)> frames,
        CancellationToken cancellationToken = default)
    {
        var created = new List<string>(frames.Count);
        for (var i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            try
            {
                created.Add(await AddFrameAsync(f.Name, f.StartPoint, f.EndPoint, f.Section, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                throw new BatchPartialMutationException(i, created, ex);
            }
        }

        return created;
    }

    async Task<IReadOnlyList<string>> AddAreasBatchAsync(
        IReadOnlyList<(string Name, IReadOnlyList<string> PointNames, string Property)> areas,
        CancellationToken cancellationToken = default)
    {
        var created = new List<string>(areas.Count);
        for (var i = 0; i < areas.Count; i++)
        {
            var a = areas[i];
            try
            {
                created.Add(await AddAreaAsync(a.Name, a.PointNames, a.Property, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                throw new BatchPartialMutationException(i, created, ex);
            }
        }

        return created;
    }

    async Task AssignRestraintsBatchAsync(
        IReadOnlyList<(string PointName, IReadOnlyList<bool> DegreesOfFreedom)> restraints,
        CancellationToken cancellationToken = default)
    {
        var completed = new List<string>(restraints.Count);
        for (var i = 0; i < restraints.Count; i++)
        {
            var r = restraints[i];
            try
            {
                await AssignRestraintAsync(r.PointName, r.DegreesOfFreedom, cancellationToken).ConfigureAwait(false);
                completed.Add(r.PointName);
            }
            catch (Exception ex)
            {
                throw new BatchPartialMutationException(i, completed, ex);
            }
        }
    }
}

public sealed class BatchPartialMutationException(
    int failedItemIndex,
    IReadOnlyList<string> completedNames,
    Exception innerException)
    : Exception(innerException.Message, innerException)
{
    public int FailedItemIndex { get; } = failedItemIndex;
    public IReadOnlyList<string> CompletedNames { get; } = completedNames;
}
