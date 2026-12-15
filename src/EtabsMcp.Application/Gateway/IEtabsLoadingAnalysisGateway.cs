using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Application.Gateway;

/// <summary>
/// Gateway contract for Phase IV loading, seismic, response spectrum, modal,
/// load combination inspection, frame distributed loads, and P-Delta configuration.
/// </summary>
public interface IEtabsLoadingAnalysisGateway
{
    // P0-06: Auto-Seismic (ASCE 7-16 native OAPI & ASCE 7-22 DatabaseTables)
    Task<AutoSeismicAsce716Definition> ReadAutoSeismicAsce716Async(string patternName, CancellationToken cancellationToken = default);
    Task<AutoSeismicAsce716Definition> SetAutoSeismicAsce716Async(AutoSeismicAsce716Definition definition, bool useV1Overload = true, CancellationToken cancellationToken = default);
    Task<AutoSeismicAsce722Definition> ReadAutoSeismicAsce722Async(string patternName, CancellationToken cancellationToken = default);
    Task<AutoSeismicAsce722Definition> SetAutoSeismicAsce722Async(AutoSeismicAsce722Definition definition, CancellationToken cancellationToken = default);

    // P0-06: Response Spectrum Functions
    Task<IReadOnlyList<string>> ListResponseSpectrumFunctionsAsync(CancellationToken cancellationToken = default);
    Task<ResponseSpectrumFunctionCurve> ReadResponseSpectrumFunctionCurveAsync(string functionName, CancellationToken cancellationToken = default);
    Task<UserResponseSpectrumFunctionDefinition> ReadUserResponseSpectrumFunctionAsync(string functionName, CancellationToken cancellationToken = default);
    Task<UserResponseSpectrumFunctionDefinition> SetUserResponseSpectrumFunctionAsync(UserResponseSpectrumFunctionDefinition definition, CancellationToken cancellationToken = default);
    Task<Asce716ResponseSpectrumFunctionDefinition> ReadAsce716ResponseSpectrumFunctionAsync(string functionName, CancellationToken cancellationToken = default);
    Task<Asce716ResponseSpectrumFunctionDefinition> SetAsce716ResponseSpectrumFunctionAsync(Asce716ResponseSpectrumFunctionDefinition definition, CancellationToken cancellationToken = default);
    Task<Asce722ResponseSpectrumFunctionDefinition> ReadAsce722ResponseSpectrumFunctionAsync(string functionName, CancellationToken cancellationToken = default);
    Task<Asce722ResponseSpectrumFunctionDefinition> SetAsce722ResponseSpectrumFunctionAsync(Asce722ResponseSpectrumFunctionDefinition definition, CancellationToken cancellationToken = default);

    // P0-06: Response Spectrum Load Cases
    Task<ResponseSpectrumLoadCaseDefinition> ReadResponseSpectrumLoadCaseAsync(string caseName, CancellationToken cancellationToken = default);
    Task<ResponseSpectrumLoadCaseDefinition> SetResponseSpectrumLoadCaseAsync(ResponseSpectrumLoadCaseDefinition definition, CancellationToken cancellationToken = default);

    // GAP-05: Multi-Pattern Static Linear & Modal Eigen / Ritz Cases + Full Load Case Inspection
    Task<StaticLinearLoadCaseDefinition> ReadStaticLinearLoadCaseAsync(string caseName, CancellationToken cancellationToken = default);
    Task<StaticLinearLoadCaseDefinition> SetStaticLinearLoadCaseAsync(StaticLinearLoadCaseDefinition definition, CancellationToken cancellationToken = default);
    Task<ModalEigenCaseDefinition> ReadModalEigenCaseAsync(string caseName, CancellationToken cancellationToken = default);
    Task<ModalEigenCaseDefinition> SetModalEigenCaseAsync(ModalEigenCaseDefinition definition, CancellationToken cancellationToken = default);
    Task<ModalRitzCaseDefinition> ReadModalRitzCaseAsync(string caseName, CancellationToken cancellationToken = default);
    Task<ModalRitzCaseDefinition> SetModalRitzCaseAsync(ModalRitzCaseDefinition definition, CancellationToken cancellationToken = default);
    Task<LoadCaseDetails> ReadLoadCaseDetailsAsync(string caseName, CancellationToken cancellationToken = default);
    async Task<IReadOnlyDictionary<string, LoadCaseDetails>> ReadLoadCaseDetailsBatchAsync(
        IReadOnlyList<string> caseNames,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, LoadCaseDetails>(caseNames.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var name in caseNames)
        {
            try
            {
                result[name] = await ReadLoadCaseDetailsAsync(name, cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcp.Domain.Errors.EtabsMcpException)
            {
            }
        }

        return result;
    }
    Task<LoadCaseDeletionResult> DeleteLoadCaseSafeAsync(string caseName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("DeleteLoadCaseSafeAsync is not implemented by this gateway.");

    // GAP-07: Full Load Combination Term Inspection
    Task<LoadCombinationDetails> ReadLoadCombinationDetailsAsync(string comboName, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LoadCombinationDetails>> ReadAllLoadCombinationDetailsAsync(CancellationToken cancellationToken = default);

    // GAP-20: Frame Distributed Line Loads
    Task<IReadOnlyList<FrameDistributedLoadItem>> ReadFrameDistributedLoadsAsync(string frameName, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FrameDistributedLoadItem>> SetFrameDistributedLoadAsync(FrameDistributedLoadAssignment assignment, CancellationToken cancellationToken = default);
    Task DeleteFrameDistributedLoadAsync(string frameName, string loadPattern, CancellationToken cancellationToken = default);

    // GAP-22: Global P-Delta & Per-Case Static Nonlinear Geometric Nonlinearity
    Task<GlobalPDeltaOptions> ReadGlobalPDeltaOptionsAsync(CancellationToken cancellationToken = default);
    Task<GlobalPDeltaOptions> SetGlobalPDeltaOptionsAsync(GlobalPDeltaOptions options, CancellationToken cancellationToken = default);
    Task<StaticNonlinearGeometricNonlinearity> ReadStaticNonlinearGeometricNonlinearityAsync(string caseName, CancellationToken cancellationToken = default);
    Task<StaticNonlinearGeometricNonlinearity> SetStaticNonlinearGeometricNonlinearityAsync(string caseName, int nonlinearGeometryTypeCode, CancellationToken cancellationToken = default);
}
