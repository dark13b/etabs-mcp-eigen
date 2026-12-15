using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EtabsMcp.Application.Editing;

public sealed class ChangeSetService(
    IEtabsChangeGateway gateway,
    IEtabsGateway lifecycle,
    SessionStateMachine session,
    PathAllowlist paths,
    ConfirmationTokenStore tokens,
    TimeProvider? clock = null,
    IEtabsConcreteDesignGateway? concreteDesignGateway = null,
    IEtabsLoadingAnalysisGateway? loadingAnalysisGateway = null,
    IEtabsPhase5ModelingGateway? phase5ModelingGateway = null)
{
    private readonly IEtabsConcreteDesignGateway? concreteDesign = concreteDesignGateway ?? gateway as IEtabsConcreteDesignGateway;
    private readonly IEtabsLoadingAnalysisGateway? loadingAnalysis = loadingAnalysisGateway ?? gateway as IEtabsLoadingAnalysisGateway;
    private readonly IEtabsPhase5ModelingGateway? phase5Modeling = phase5ModelingGateway ?? gateway as IEtabsPhase5ModelingGateway;
    private const int MaxOperations = 1000;
    private const int MaxPendingChangeSets = 50;
    private const int MaxPreviewAffectedObjects = 50;
    private const int MaxPreviewMaterialChanges = 50;
    internal const double LengthReadBackAbsToleranceMeters = 1e-9;
    internal const double FactorReadBackAbsTolerance = 1e-9;
    internal const double RelativeReadBackTolerance = 1e-9;
    private readonly ConcurrentDictionary<string, PendingChangeSet> pending = new(StringComparer.Ordinal);
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object pendingSync = new();

    public async Task<ChangeSetPreview> PreviewAsync(string changeSetId, string expectedModelRevision, IReadOnlyList<ChangeSetOperation> operations, CancellationToken token = default)
    {
        DemandOpenModel(); Exact(changeSetId, "change_set_id"); DemandRevision(expectedModelRevision);
        if (operations.Count == 0) throw Invalid("A change set requires at least one operation.");
        if (operations.Count > MaxOperations) throw new EtabsMcpException(ErrorCode.ResponseTooLarge, $"A change set is limited to {MaxOperations} operations.");
        if (operations.Select(item => item.OperationId).Distinct(StringComparer.Ordinal).Count() != operations.Count) throw Invalid("operation_id values must be unique.");
        if (await gateway.IsModelLockedAsync(token).ConfigureAwait(false)) throw new EtabsMcpException(ErrorCode.ModelLocked, "The ETABS model must be unlocked before mutation.");
        var warnings = new List<string>();
        var seenObjects = new HashSet<string>(StringComparer.Ordinal);
        var affectedObjectItems = new List<string>();
        var materialChanges = new List<string>();
        foreach (var operation in operations)
        {
            Exact(operation.OperationId, "operation_id"); Exact(operation.ObjectName, "object_name");
            string summaryLine;
            if (operation.Type.Equals("modify_frame_section_assignment", StringComparison.Ordinal))
            {
                Exact(operation.Section ?? string.Empty, "section");
                var currentSection = await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false);
                if (currentSection is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                if (!await gateway.FrameSectionExistsAsync(operation.Section!, token).ConfigureAwait(false)) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame section '{operation.Section}' was not found.");
                summaryLine = $"{operation.OperationId}: assign frame '{operation.ObjectName}' section '{currentSection}' -> '{operation.Section}'";
            }
            else if (operation.Type.Equals("modify_restraint", StringComparison.Ordinal))
            {
                if (operation.DegreesOfFreedom is not { Length: 6 }) throw Invalid("modify_restraint requires exactly six degrees_of_freedom flags.");
                var currentRestraint = await gateway.GetPointRestraintAsync(operation.ObjectName, token).ConfigureAwait(false);
                if (currentRestraint is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Point '{operation.ObjectName}' was not found.");
                summaryLine = $"{operation.OperationId}: set point '{operation.ObjectName}' restraint [{FormatFlags(currentRestraint)}] -> [{FormatFlags(operation.DegreesOfFreedom)}]";
            }
            else if (operation.Type.Equals("modify_frame_releases", StringComparison.Ordinal))
            {
                if (operation.ReleasesStart is not { Length: 6 } || operation.ReleasesEnd is not { Length: 6 } || operation.PartialFixityStart is not { Length: 6 } || operation.PartialFixityEnd is not { Length: 6 } || operation.PartialFixityStart.Any(value => !double.IsFinite(value)) || operation.PartialFixityEnd.Any(value => !double.IsFinite(value))) throw Invalid("modify_frame_releases requires four finite six-element arrays.");
                if (await gateway.GetFrameReleasesAsync(operation.ObjectName, token).ConfigureAwait(false) is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                var hasPartial = operation.PartialFixityStart.Any(value => value != 0d) || operation.PartialFixityEnd.Any(value => value != 0d);
                summaryLine = hasPartial
                    ? $"{operation.OperationId}: set frame '{operation.ObjectName}' releases start=[{FormatFlags(operation.ReleasesStart)}] end=[{FormatFlags(operation.ReleasesEnd)}] partial_start=[{FormatNumbers(operation.PartialFixityStart)}] partial_end=[{FormatNumbers(operation.PartialFixityEnd)}]"
                    : $"{operation.OperationId}: set frame '{operation.ObjectName}' releases start=[{FormatFlags(operation.ReleasesStart)}] end=[{FormatFlags(operation.ReleasesEnd)}]";
            }
            else if (operation.Type.Equals("modify_frame_end_offsets", StringComparison.Ordinal))
            {
                if (operation.AutomaticEndOffsets is null || operation.EndOffsetStartMeters is not { } start || operation.EndOffsetEndMeters is not { } end || operation.RigidZoneFactor is not { } rigidZone || !double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(rigidZone) || start < 0 || end < 0 || rigidZone is < 0 or > 1) throw Invalid("modify_frame_end_offsets requires finite non-negative offsets and a rigid_zone_factor between 0 and 1.");
                if (await gateway.GetFrameEndOffsetAsync(operation.ObjectName, token).ConfigureAwait(false) is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                summaryLine = $"{operation.OperationId}: set frame '{operation.ObjectName}' end offsets auto={operation.AutomaticEndOffsets.Value}, start={FormatNum(start)}m, end={FormatNum(end)}m, rigid_zone={FormatNum(rigidZone)}";
            }
            else if (operation.Type.Equals("modify_load_case", StringComparison.Ordinal))
            {
                if (operation.LoadTypes is not { Length: > 0 } || operation.LoadNames is null || operation.LoadScaleFactors is null || operation.LoadTypes.Length != operation.LoadNames.Length || operation.LoadTypes.Length != operation.LoadScaleFactors.Length || operation.LoadScaleFactors.Any(value => !double.IsFinite(value)) || operation.LoadTypes.Any(type => !type.Equals("Load", StringComparison.Ordinal))) throw Invalid("modify_load_case requires equally sized non-empty Load types, exact pattern names, and finite scale factors.");
                if (await gateway.GetStaticLoadCaseAsync(operation.ObjectName, token).ConfigureAwait(false) is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Linear-static load case '{operation.ObjectName}' was not found.");
                foreach (var pattern in operation.LoadNames) { Exact(pattern, "load_name"); if (!await gateway.LoadPatternExistsAsync(pattern, token).ConfigureAwait(false)) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Load pattern '{pattern}' was not found."); }
                var terms = operation.LoadNames.Zip(operation.LoadScaleFactors, (name, factor) => $"{name}*{FormatNum(factor)}");
                summaryLine = $"{operation.OperationId}: set static load case '{operation.ObjectName}' loads [{string.Join(", ", terms)}]";
            }
            else if (operation.Type.Equals("modify_load_combo", StringComparison.Ordinal))
            {
                if (operation.CombinationTermTypes is not { Length: > 0 } || operation.CombinationTermNames is null || operation.CombinationScaleFactors is null || operation.CombinationTermTypes.Length != operation.CombinationTermNames.Length || operation.CombinationTermTypes.Length != operation.CombinationScaleFactors.Length || operation.CombinationScaleFactors.Any(value => !double.IsFinite(value)) || operation.CombinationTermTypes.Any(type => !type.Equals("LoadCase", StringComparison.Ordinal))) throw Invalid("modify_load_combo requires equally sized non-empty LoadCase term arrays and finite scale factors.");
                if (await gateway.GetResponseComboAsync(operation.ObjectName, token).ConfigureAwait(false) is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Response combination '{operation.ObjectName}' was not found.");
                foreach (var caseName in operation.CombinationTermNames) { Exact(caseName, "combination_term_name"); if (!await gateway.LinearStaticLoadCaseExistsAsync(caseName, token).ConfigureAwait(false)) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Linear-static load case '{caseName}' was not found."); }
                var terms = operation.CombinationTermNames.Zip(operation.CombinationScaleFactors, (name, factor) => $"{name}*{FormatNum(factor)}");
                summaryLine = $"{operation.OperationId}: set load combo '{operation.ObjectName}' terms [{string.Join(", ", terms)}]";
            }
            else if (operation.Type.Equals("delete_object", StringComparison.Ordinal))
            {
                if (!string.Equals(operation.ObjectType, "frame", StringComparison.OrdinalIgnoreCase)) throw Invalid("delete_object currently supports object_type=frame only.");
                if (await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false) is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                warnings.Add($"Destructive operation: frame '{operation.ObjectName}' will be deleted after backup.");
                summaryLine = $"{operation.OperationId}: DELETE {operation.ObjectType} '{operation.ObjectName}'";
            }
            else if (operation.Type.Equals("rename_object", StringComparison.Ordinal))
            {
                if (!string.Equals(operation.ObjectType, "frame", StringComparison.OrdinalIgnoreCase)) throw Invalid("rename_object currently supports object_type=frame only.");
                Exact(operation.NewName ?? string.Empty, "new_name");
                if (await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false) is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                if (await gateway.GetFrameSectionAsync(operation.NewName!, token).ConfigureAwait(false) is not null) throw new EtabsMcpException(ErrorCode.NameConflict, $"Frame name '{operation.NewName}' already exists.");
                summaryLine = $"{operation.OperationId}: rename {operation.ObjectType} '{operation.ObjectName}' -> '{operation.NewName}'";
            }
            else if (operation.Type.Equals("delete_load_case", StringComparison.Ordinal))
            {
                if (operation.ObjectName.Trim().StartsWith('~')) throw new EtabsMcpException(ErrorCode.InvalidIdentifier, $"Cannot delete ETABS system auto-generated load case '{operation.ObjectName}'.");
                warnings.Add($"Destructive operation: load case '{operation.ObjectName}' will be deleted after dependency check and backup.");
                summaryLine = $"{operation.OperationId}: DELETE load case '{operation.ObjectName}' (dependency-checked)";
            }
            else if (operation.Type.Equals("set_concrete_design_preference", StringComparison.Ordinal))
            {
                var item = ConcreteDesignCodeSchema.ResolvePreferenceItem(operation.DesignKey, operation.DesignItem);
                if (!operation.DesignValue.HasValue || !double.IsFinite(operation.DesignValue.Value)) throw Invalid("set_concrete_design_preference requires finite design_value.");
                summaryLine = $"{operation.OperationId}: set concrete design preference item {item} ({operation.DesignKey ?? $"item_{item}"}) = {FormatNum(operation.DesignValue.Value)}";
            }
            else if (operation.Type.Equals("set_concrete_design_overwrite", StringComparison.Ordinal))
            {
                var item = ConcreteDesignCodeSchema.ResolveOverwriteItem(operation.DesignKey, operation.DesignItem);
                if (!operation.DesignValue.HasValue || !double.IsFinite(operation.DesignValue.Value)) throw Invalid("set_concrete_design_overwrite requires finite design_value.");
                var isGroup = string.Equals(operation.ObjectType, "group", StringComparison.OrdinalIgnoreCase);
                if (!isGroup && await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false) is null)
                    throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                summaryLine = $"{operation.OperationId}: set concrete design overwrite item {item} on {(isGroup ? "group" : "frame")} '{operation.ObjectName}' = {FormatNum(operation.DesignValue.Value)}";
            }
            else if (operation.Type.Equals("reset_concrete_design_overwrite", StringComparison.Ordinal))
            {
                var item = ConcreteDesignCodeSchema.ResolveOverwriteItem(operation.DesignKey, operation.DesignItem);
                var isGroup = string.Equals(operation.ObjectType, "group", StringComparison.OrdinalIgnoreCase);
                if (!isGroup && await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false) is null)
                    throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Frame '{operation.ObjectName}' was not found.");
                summaryLine = $"{operation.OperationId}: reset concrete design overwrite item {item} on {(isGroup ? "group" : "frame")} '{operation.ObjectName}' to program default";
            }
            else if (operation.Type.Equals("cleanup_unused_definitions", StringComparison.Ordinal))
            {
                warnings.Add("Explicit unused template definition cleanup will delete only provably unreferenced frame sections, area sections, and materials after backup.");
                summaryLine = $"{operation.OperationId}: cleanup provably unused template definitions";
            }
            else throw Invalid($"Unsupported operation type '{operation.Type}'.");

            if (seenObjects.Add(operation.ObjectName) && affectedObjectItems.Count < MaxPreviewAffectedObjects)
            {
                affectedObjectItems.Add(operation.ObjectName);
            }

            if (materialChanges.Count < MaxPreviewMaterialChanges)
            {
                materialChanges.Add(summaryLine);
            }
        }
        var modelInstanceId = DemandModelInstance();
        var modelPath = CanonicalApprovalDigest.NormalizeModelPath(session.Snapshot.ModelPath);
        var modelFingerprint = CanonicalApprovalDigest.ComputeModelFingerprint(modelPath, modelInstanceId);
        var copy = Clone(operations);
        var payloadDigest = Digest(changeSetId, copy);
        (string Token, DateTimeOffset ExpiresAt) grant;
        lock (pendingSync)
        {
            SweepExpiredPending();
            if (!pending.ContainsKey(changeSetId) && pending.Count >= MaxPendingChangeSets)
                throw new EtabsMcpException(ErrorCode.ResponseTooLarge, $"At most {MaxPendingChangeSets} outstanding change-set previews are allowed.");
            grant = tokens.Issue(
                changeSetId,
                expectedModelRevision,
                modelInstanceId,
                payloadDigest,
                toolName: "apply_change_set",
                modelPath: modelPath,
                modelFingerprint: modelFingerprint,
                summary: $"Apply change set '{changeSetId}' ({copy.Length} operation(s)) to '{modelPath}' revision '{expectedModelRevision}'.");
            pending[changeSetId] = new(expectedModelRevision, modelInstanceId, modelPath, modelFingerprint, payloadDigest, copy, grant.ExpiresAt);
        }
        var affectedObjects = new ChangeSetAffectedObjects(
            affectedObjectItems,
            seenObjects.Count,
            affectedObjectItems.Count,
            seenObjects.Count > affectedObjectItems.Count);
        var materialChangesTruncated = copy.Length > materialChanges.Count;
        var validationStatus = warnings.Count > 0 ? "valid_with_warnings" : "valid";
        var approvalNote = $"Human operator approval required before calling apply_change_set (confirmation tokens verify payload/revision integrity only and do not replace human authorization). Review material_changes and apply change_set_id '{changeSetId}' with confirmation_token before {grant.ExpiresAt:O}. A timestamped backup will be created before applying {copy.Length} operation(s).";
        return new(
            changeSetId,
            expectedModelRevision,
            copy.Length,
            affectedObjects,
            materialChanges,
            materialChangesTruncated,
            validationStatus,
            warnings,
            payloadDigest,
            approvalNote,
            grant.Token,
            grant.ExpiresAt);
    }

    public async Task<ChangeSetApplyResult> ApplyAsync(string changeSetId, string confirmationToken, CancellationToken token = default)
    {
        DemandOpenModel();
        if (!pending.TryGetValue(changeSetId, out var changeSet)) throw new EtabsMcpException(ErrorCode.ConfirmationRequired, "Preview this change set before applying it.");
        if (changeSet.ExpiresAt <= clock.GetUtcNow())
        {
            ((ICollection<KeyValuePair<string, PendingChangeSet>>)pending).Remove(new(changeSetId, changeSet));
            throw new EtabsMcpException(ErrorCode.ConfirmationExpired, "Confirmation token has expired; preview the change set again.");
        }
        DemandRevision(changeSet.Revision);
        DemandModelInstance(changeSet.ModelInstanceId);
        if (await gateway.IsModelLockedAsync(token).ConfigureAwait(false))
            throw new EtabsMcpException(ErrorCode.ModelLocked, "The ETABS model is locked; unlock it before applying the change set.");
        var currentModelPath = CanonicalApprovalDigest.NormalizeModelPath(session.Snapshot.ModelPath);
        var currentModelFingerprint = CanonicalApprovalDigest.ComputeModelFingerprint(currentModelPath, changeSet.ModelInstanceId);
        tokens.Consume(
            confirmationToken,
            changeSetId,
            changeSet.Revision,
            changeSet.ModelInstanceId,
            changeSet.PayloadDigest,
            toolName: "apply_change_set",
            modelPath: currentModelPath,
            modelFingerprint: currentModelFingerprint);
        if (!((ICollection<KeyValuePair<string, PendingChangeSet>>)pending).Remove(new(changeSetId, changeSet)))
            throw new EtabsMcpException(ErrorCode.ConfirmationRequired, "Preview the exact change set again before applying it.");
        DemandModelInstance(changeSet.ModelInstanceId);
        var sourcePath = session.Snapshot.ModelPath!; if (!paths.IsAllowed(sourcePath)) throw new EtabsMcpException(ErrorCode.PathNotAllowed, "The open model path is not allowlisted for backup.");
        await gateway.SaveCurrentAsync(token).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(sourcePath)!; var stem = Path.GetFileNameWithoutExtension(sourcePath); var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff");
        var backupPath = Path.Combine(directory, $"{stem}.backup-{stamp}.edb");
        try { File.Copy(sourcePath, backupPath, false); } catch (Exception exception) { throw new EtabsMcpException(ErrorCode.BackupFailed, $"Mandatory backup failed: {SafeErrorMessages.FromException(exception).SafeMessage}"); }
        var applied = new List<string>();
        foreach (var operation in changeSet.Operations)
        {
            try
            {
                if (operation.Type.Equals("modify_frame_section_assignment", StringComparison.Ordinal))
                {
                    await gateway.SetFrameSectionAsync(operation.ObjectName, operation.Section!, token).ConfigureAwait(false);
                    var actual = await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (!string.Equals(actual, operation.Section, StringComparison.Ordinal)) throw new InvalidOperationException($"Read-back returned section '{actual}'.");
                }
                else if (operation.Type.Equals("modify_restraint", StringComparison.Ordinal))
                {
                    await gateway.SetPointRestraintAsync(operation.ObjectName, operation.DegreesOfFreedom!, token).ConfigureAwait(false);
                    var actual = await gateway.GetPointRestraintAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (actual is null || !actual.SequenceEqual(operation.DegreesOfFreedom!)) throw new InvalidOperationException("Read-back returned different restraint flags.");
                }
                else if (operation.Type.Equals("modify_frame_releases", StringComparison.Ordinal))
                {
                    await gateway.SetFrameReleasesAsync(operation.ObjectName, operation.ReleasesStart!, operation.ReleasesEnd!, operation.PartialFixityStart!, operation.PartialFixityEnd!, token).ConfigureAwait(false);
                    var actual = await gateway.GetFrameReleasesAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (actual is null
                        || !actual.Start.SequenceEqual(operation.ReleasesStart!)
                        || !actual.End.SequenceEqual(operation.ReleasesEnd!)
                        || !NearlyEqualSequence(actual.PartialStart, operation.PartialFixityStart!, FactorReadBackAbsTolerance, RelativeReadBackTolerance)
                        || !NearlyEqualSequence(actual.PartialEnd, operation.PartialFixityEnd!, FactorReadBackAbsTolerance, RelativeReadBackTolerance))
                        throw new InvalidOperationException("Read-back returned different frame-release values.");
                }
                else if (operation.Type.Equals("modify_frame_end_offsets", StringComparison.Ordinal))
                {
                    var expected = new FrameEndOffsetState(operation.AutomaticEndOffsets!.Value, operation.EndOffsetStartMeters!.Value, operation.EndOffsetEndMeters!.Value, operation.RigidZoneFactor!.Value);
                    await gateway.SetFrameEndOffsetAsync(operation.ObjectName, expected, token).ConfigureAwait(false);
                    var actual = await gateway.GetFrameEndOffsetAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (actual is null || !EndOffsetsMatch(actual, expected)) throw new InvalidOperationException("Read-back returned different frame-end offsets.");
                }
                else if (operation.Type.Equals("modify_load_case", StringComparison.Ordinal))
                {
                    var expected = new StaticLoadCaseState(operation.LoadTypes!, operation.LoadNames!, operation.LoadScaleFactors!);
                    await gateway.SetStaticLoadCaseAsync(operation.ObjectName, expected, token).ConfigureAwait(false);
                    var actual = await gateway.GetStaticLoadCaseAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (actual is null
                        || !actual.Types.SequenceEqual(expected.Types)
                        || !actual.Names.SequenceEqual(expected.Names)
                        || !NearlyEqualSequence(actual.ScaleFactors, expected.ScaleFactors, FactorReadBackAbsTolerance, RelativeReadBackTolerance))
                        throw new InvalidOperationException("Read-back returned different linear-static load-case loads.");
                }
                else if (operation.Type.Equals("modify_load_combo", StringComparison.Ordinal))
                {
                    var expected = new ResponseComboState(operation.CombinationTermTypes!, operation.CombinationTermNames!, operation.CombinationScaleFactors!);
                    await gateway.SetResponseComboAsync(operation.ObjectName, expected, token).ConfigureAwait(false);
                    var actual = await gateway.GetResponseComboAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (actual is null
                        || !actual.TermTypes.SequenceEqual(expected.TermTypes)
                        || !actual.TermNames.SequenceEqual(expected.TermNames)
                        || !NearlyEqualSequence(actual.ScaleFactors, expected.ScaleFactors, FactorReadBackAbsTolerance, RelativeReadBackTolerance))
                        throw new InvalidOperationException("Read-back returned different response-combination terms.");
                }
                else if (operation.Type.Equals("delete_object", StringComparison.Ordinal))
                {
                    await gateway.DeleteFrameAsync(operation.ObjectName, token).ConfigureAwait(false);
                    if (await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false) is not null) throw new InvalidOperationException("Read-back still found the deleted frame.");
                }
                else if (operation.Type.Equals("rename_object", StringComparison.Ordinal))
                {
                    await gateway.RenameFrameAsync(operation.ObjectName, operation.NewName!, token).ConfigureAwait(false);
                    if (await gateway.GetFrameSectionAsync(operation.ObjectName, token).ConfigureAwait(false) is not null || await gateway.GetFrameSectionAsync(operation.NewName!, token).ConfigureAwait(false) is null) throw new InvalidOperationException("Read-back did not confirm the frame rename.");
                }
                else if (operation.Type.Equals("delete_load_case", StringComparison.Ordinal))
                {
                    var gw = loadingAnalysis ?? throw new InvalidOperationException("IEtabsLoadingAnalysisGateway is not configured.");
                    await gw.DeleteLoadCaseSafeAsync(operation.ObjectName, token).ConfigureAwait(false);
                }
                else if (operation.Type.Equals("set_concrete_design_preference", StringComparison.Ordinal))
                {
                    var gw = concreteDesign ?? throw new InvalidOperationException("IEtabsConcreteDesignGateway is not configured.");
                    var item = ConcreteDesignCodeSchema.ResolvePreferenceItem(operation.DesignKey, operation.DesignItem);
                    await gw.SetConcreteDesignPreferenceAsync(item, operation.DesignValue!.Value, token).ConfigureAwait(false);
                }
                else if (operation.Type.Equals("set_concrete_design_overwrite", StringComparison.Ordinal))
                {
                    var gw = concreteDesign ?? throw new InvalidOperationException("IEtabsConcreteDesignGateway is not configured.");
                    var item = ConcreteDesignCodeSchema.ResolveOverwriteItem(operation.DesignKey, operation.DesignItem);
                    if (string.Equals(operation.ObjectType, "group", StringComparison.OrdinalIgnoreCase))
                    {
                        await gw.SetConcreteDesignOverwriteByGroupAsync(operation.ObjectName, item, operation.DesignValue!.Value, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await gw.SetConcreteDesignOverwriteAsync(operation.ObjectName, item, operation.DesignValue!.Value, token).ConfigureAwait(false);
                    }
                }
                else if (operation.Type.Equals("reset_concrete_design_overwrite", StringComparison.Ordinal))
                {
                    var gw = concreteDesign ?? throw new InvalidOperationException("IEtabsConcreteDesignGateway is not configured.");
                    var item = ConcreteDesignCodeSchema.ResolveOverwriteItem(operation.DesignKey, operation.DesignItem);
                    if (string.Equals(operation.ObjectType, "group", StringComparison.OrdinalIgnoreCase))
                    {
                        await gw.ResetConcreteDesignOverwriteByGroupAsync(operation.ObjectName, item, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await gw.ResetConcreteDesignOverwriteAsync(operation.ObjectName, item, token).ConfigureAwait(false);
                    }
                }
                else if (operation.Type.Equals("cleanup_unused_definitions", StringComparison.Ordinal))
                {
                    var gw = phase5Modeling ?? throw new InvalidOperationException("IEtabsPhase5ModelingGateway is not configured.");
                    await gw.CleanupUnusedDefinitionsAsync(new UnusedDefinitionCleanupRequest(ExcludeNames: operation.LoadNames), token).ConfigureAwait(false);
                }
                applied.Add(operation.OperationId);
            }
            catch (EtabsMcpException exception) when (exception.Code == ErrorCode.UncertainMutationState)
            {
                if (applied.Count > 0) MarkMutatedBestEffort();
                throw new EtabsMcpException(
                    ErrorCode.UncertainMutationState,
                    $"Change set outcome is indeterminate after [{string.Join(",", applied)}]; operation '{operation.OperationId}' timed out or was cancelled inside COM. Its completion state is unknown. Restore backup '{Path.GetFileName(backupPath)}' to recover.",
                    exception);
            }
            catch (Exception exception)
            {
                if (applied.Count > 0) MarkMutatedBestEffort();
                throw new EtabsMcpException(ErrorCode.PartialMutation, $"Change set stopped after [{string.Join(",", applied)}]; operation '{operation.OperationId}' failed: {SafeErrorMessages.FromException(exception).SafeMessage}. Restore backup '{Path.GetFileName(backupPath)}' to recover.");
            }
        }
        // Every step below runs after at least one mutation has already reached the model.
        // Revision calculation, Save-As and the session bookkeeping are therefore all inside
        // one protected region: any failure here is a partial mutation, never a generic
        // internal error and never a success.
        string savedPath;
        try
        {
            var nextRevision = SessionStateMachine.NextRevision(session.Snapshot.ModelRevision);
            savedPath = Path.Combine(directory, $"{stem}_{nextRevision}.edb");
            await gateway.SaveAsChangeAsync(savedPath, token).ConfigureAwait(false);
            session.MarkModelMutated(savedPath);
        }
        catch (Exception exception)
        {
            MarkMutatedBestEffort();
            throw new EtabsMcpException(
                ErrorCode.PartialMutation,
                $"Operations [{string.Join(",", applied)}] were applied to the open model, but the post-mutation step failed: {SafeErrorMessages.FromException(exception).SafeMessage}. The model is already changed and was not saved as a new revision. Restore backup '{Path.GetFileName(backupPath)}' to recover, and re-read model state before retrying.",
                exception);
        }
        return new(changeSetId, backupPath, savedPath, session.Snapshot.ModelRevision, applied);
    }

    public async Task<object> RestoreBackupAsync(string backupPath, CancellationToken token = default)
    {
        DemandOpenModel(allowUncertainMutation: true); var canonical = Path.GetFullPath(backupPath);
        if (!paths.IsAllowed(canonical) || !File.Exists(canonical) || !Path.GetFileName(canonical).Contains(".backup-", StringComparison.Ordinal) || !Path.GetExtension(canonical).Equals(".edb", StringComparison.OrdinalIgnoreCase))
            throw new EtabsMcpException(ErrorCode.PathNotAllowed, "Restore requires an existing allowlisted .backup-*.edb file.");
        await lifecycle.OpenModelAsync(canonical, token).ConfigureAwait(false);
        session.ReconcileUncertainMutation();
        session.MarkModelMutated(canonical);
        return new { restored_path = canonical, model_revision = session.Snapshot.ModelRevision };
    }

    private void MarkMutatedBestEffort()
    {
        // The model is already changed, so the session must stop advertising the pre-mutation
        // revision. Failing to record that must never replace the original failure.
        try { session.MarkModelMutated(); }
        catch { /* Intentionally swallowed: the caller is about to throw the real failure. */ }
    }
    private void DemandOpenModel(bool allowUncertainMutation = false)
    {
        if (session.Snapshot.State != SessionConnectionState.ModelOpen || string.IsNullOrWhiteSpace(session.Snapshot.ModelPath))
            throw new EtabsMcpException(ErrorCode.NoModelOpen, "An existing saved ETABS model must be open.");
        if (!allowUncertainMutation && session.Snapshot.MutationStateUncertain)
            throw new EtabsMcpException(ErrorCode.UncertainMutationState, "A previous mutating ETABS call timed out or was cancelled while executing in COM. Reconcile model state or restore backup before issuing further mutations.");
    }
    private void DemandRevision(string revision) { if (!string.Equals(revision, session.Snapshot.ModelRevision, StringComparison.Ordinal)) throw new EtabsMcpException(ErrorCode.RevisionMismatch, $"Expected revision {revision}, current revision is {session.Snapshot.ModelRevision}."); }
    private static void Exact(string value, string field) { if (string.IsNullOrWhiteSpace(value) || ModelNameFilter.Normalize(value).Length == 0) throw Invalid($"{field} must be exact and non-empty."); }
    private string DemandModelInstance()
    {
        return session.Snapshot.ModelInstanceId
            ?? throw new EtabsMcpException(ErrorCode.InvalidSessionState, "The open model has no session identity.");
    }
    private void DemandModelInstance(string modelInstanceId)
    {
        if (!string.Equals(modelInstanceId, DemandModelInstance(), StringComparison.Ordinal))
            throw new EtabsMcpException(ErrorCode.RevisionMismatch, "The open model differs from the model that was previewed.");
    }
    private static ChangeSetOperation[] Clone(IReadOnlyList<ChangeSetOperation> operations) => operations.Select(operation => operation with
    {
        DegreesOfFreedom = operation.DegreesOfFreedom?.ToArray(),
        ReleasesStart = operation.ReleasesStart?.ToArray(),
        ReleasesEnd = operation.ReleasesEnd?.ToArray(),
        PartialFixityStart = operation.PartialFixityStart?.ToArray(),
        PartialFixityEnd = operation.PartialFixityEnd?.ToArray(),
        LoadTypes = operation.LoadTypes?.ToArray(),
        LoadNames = operation.LoadNames?.ToArray(),
        LoadScaleFactors = operation.LoadScaleFactors?.ToArray(),
        CombinationTermTypes = operation.CombinationTermTypes?.ToArray(),
        CombinationTermNames = operation.CombinationTermNames?.ToArray(),
        CombinationScaleFactors = operation.CombinationScaleFactors?.ToArray()
    }).ToArray();
    private static string Digest(string changeSetId, IReadOnlyList<ChangeSetOperation> operations) =>
        CanonicalApprovalDigest.ComputeToolPayloadDigest("apply_change_set", new { change_set_id = changeSetId, operations });
    private static string FormatFlags(IReadOnlyList<bool> flags) => string.Join(",", flags.Select(flag => flag ? "T" : "F"));
    private static string FormatNumbers(IReadOnlyList<double> values) => string.Join(",", values.Select(FormatNum));
    private static string FormatNum(double value) => value.ToString(CultureInfo.InvariantCulture);
    internal static bool NearlyEqual(double actual, double expected, double absTolerance, double relTolerance)
    {
        if (!double.IsFinite(actual) || !double.IsFinite(expected)) return false;
        var diff = Math.Abs(actual - expected);
        var scale = Math.Max(Math.Abs(actual), Math.Abs(expected));
        return diff <= Math.Max(absTolerance, relTolerance * scale);
    }
    private static bool NearlyEqualSequence(IReadOnlyList<double> actual, IReadOnlyList<double> expected, double absTolerance, double relTolerance)
    {
        if (actual.Count != expected.Count) return false;
        for (var i = 0; i < actual.Count; i++)
        {
            if (!NearlyEqual(actual[i], expected[i], absTolerance, relTolerance)) return false;
        }
        return true;
    }
    private static bool EndOffsetsMatch(FrameEndOffsetState actual, FrameEndOffsetState expected) =>
        actual.Automatic == expected.Automatic
        && NearlyEqual(actual.StartMeters, expected.StartMeters, LengthReadBackAbsToleranceMeters, RelativeReadBackTolerance)
        && NearlyEqual(actual.EndMeters, expected.EndMeters, LengthReadBackAbsToleranceMeters, RelativeReadBackTolerance)
        && NearlyEqual(actual.RigidZoneFactor, expected.RigidZoneFactor, FactorReadBackAbsTolerance, RelativeReadBackTolerance);
    private static EtabsMcpException Invalid(string message) => new(ErrorCode.ChangeSetInvalid, message);
    private void SweepExpiredPending()
    {
        foreach (var entry in pending.Where(entry => entry.Value.ExpiresAt <= clock.GetUtcNow()))
            ((ICollection<KeyValuePair<string, PendingChangeSet>>)pending).Remove(entry);
    }

    private sealed record PendingChangeSet(string Revision, string ModelInstanceId, string ModelPath, string ModelFingerprint, string PayloadDigest, IReadOnlyList<ChangeSetOperation> Operations, DateTimeOffset ExpiresAt);
}
