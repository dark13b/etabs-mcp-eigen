using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Editing;

public sealed partial class ModelEditingService
{
    private const int MaxBulkRunChunkSize = 250;

    private static bool TryCollectBulkRun(
        IReadOnlyList<BatchStep> steps,
        int startIndex,
        out int endExclusive)
    {
        endExclusive = startIndex;
        if (!IsBulkEligibleStep(steps[startIndex]))
        {
            return false;
        }

        var op = steps[startIndex].NormalizedOp;
        var limit = Math.Min(steps.Count, startIndex + MaxBulkRunChunkSize);
        var i = startIndex + 1;
        while (i < limit && steps[i].NormalizedOp == op && IsBulkEligibleStep(steps[i]))
        {
            i++;
        }

        if (i - startIndex < 2)
        {
            return false;
        }

        endExclusive = i;
        return true;
    }

    private static bool IsBulkEligibleStep(BatchStep step) => step.NormalizedOp switch
    {
        "add_point" => true,
        "add_frame" => step.Operation.Modifiers is not { Count: > 0 } && !step.Operation.LocalAxisDegrees.HasValue,
        "add_area" => step.Operation.Modifiers is not { Count: > 0 },
        "assign_restraint" => true,
        _ => false
    };

    private async Task<(int MutatedCount, BatchModelCreationResult? FailureResult)> ExecuteBulkRunAsync(
        IReadOnlyList<BatchStep> steps,
        int startIndex,
        int runCount,
        int totalInputOperations,
        Dictionary<string, string> pointNameMap,
        Dictionary<string, string> frameNameMap,
        Dictionary<string, string> areaNameMap,
        Dictionary<string, string> remappedNames,
        Dictionary<string, int> countsByOp,
        List<string> reusedExistingDefaults,
        List<BatchAppliedStep> applied,
        int mutatedCount,
        CancellationToken token)
    {
        var op = steps[startIndex].NormalizedOp;
        try
        {
            switch (op)
            {
                case "add_point":
                {
                    var payload = new List<(string Name, double X, double Y, double Z)>(runCount);
                    for (var i = 0; i < runCount; i++)
                    {
                        var o = steps[startIndex + i].Operation;
                        var n = Name(o.Name ?? string.Empty);
                        payload.Add((n, o.Values![0], o.Values[1], o.Values[2]));
                    }

                    var created = await editor.AddPointsBatchAsync(payload, token).ConfigureAwait(false);
                    for (var i = 0; i < created.Count; i++)
                    {
                        RecordPointCreated(steps[startIndex + i], payload[i].Name, created[i], pointNameMap, remappedNames, countsByOp, applied);
                        mutatedCount++;
                    }

                    return (mutatedCount, null);
                }
                case "add_frame":
                {
                    var payload = new List<(string Name, string StartPoint, string EndPoint, string Section)>(runCount);
                    for (var i = 0; i < runCount; i++)
                    {
                        var o = steps[startIndex + i].Operation;
                        var n = Name(o.Name ?? string.Empty);
                        var p1 = ResolveMappedName(Name(o.Names![0]), pointNameMap);
                        var p2 = ResolveMappedName(Name(o.Names[1]), pointNameMap);
                        var sec = Name(o.Ref ?? string.Empty);
                        payload.Add((n, p1, p2, sec));
                    }

                    var created = await editor.AddFramesBatchAsync(payload, token).ConfigureAwait(false);
                    for (var i = 0; i < created.Count; i++)
                    {
                        RecordFrameCreated(steps[startIndex + i], payload[i].Name, created[i], frameNameMap, remappedNames, countsByOp, applied);
                        mutatedCount++;
                    }

                    return (mutatedCount, null);
                }
                case "add_area":
                {
                    var payload = new List<(string Name, IReadOnlyList<string> PointNames, string Property)>(runCount);
                    for (var i = 0; i < runCount; i++)
                    {
                        var o = steps[startIndex + i].Operation;
                        var n = Name(o.Name ?? string.Empty);
                        var pts = o.Names!.Select(p => ResolveMappedName(Name(p), pointNameMap)).ToArray();
                        var prop = Name(o.Ref ?? string.Empty);
                        payload.Add((n, pts, prop));
                    }

                    var created = await editor.AddAreasBatchAsync(payload, token).ConfigureAwait(false);
                    for (var i = 0; i < created.Count; i++)
                    {
                        RecordAreaCreated(steps[startIndex + i], payload[i].Name, created[i], areaNameMap, remappedNames, countsByOp, applied);
                        mutatedCount++;
                    }

                    return (mutatedCount, null);
                }
                case "assign_restraint":
                {
                    var payload = new List<(string PointName, IReadOnlyList<bool> DegreesOfFreedom)>(runCount);
                    for (var i = 0; i < runCount; i++)
                    {
                        var o = steps[startIndex + i].Operation;
                        var pt = ResolveMappedName(Name(o.Target ?? string.Empty), pointNameMap);
                        payload.Add((pt, o.Flags!));
                    }

                    await editor.AssignRestraintsBatchAsync(payload, token).ConfigureAwait(false);
                    for (var i = 0; i < payload.Count; i++)
                    {
                        var step = steps[startIndex + i];
                        applied.Add(new BatchAppliedStep(step.OriginalIndex, step.NormalizedOp, payload[i].PointName));
                        countsByOp[step.NormalizedOp] = countsByOp.TryGetValue(step.NormalizedOp, out var existing) ? existing + 1 : 1;
                        mutatedCount++;
                    }

                    return (mutatedCount, null);
                }
                default:
                    throw new InvalidOperationException($"Unexpected bulk op '{op}'.");
            }
        }
        catch (BatchPartialMutationException partial)
        {
            for (var i = 0; i < partial.CompletedNames.Count; i++)
            {
                var step = steps[startIndex + i];
                var actual = partial.CompletedNames[i];
                switch (op)
                {
                    case "add_point":
                        RecordPointCreated(step, Name(step.Operation.Name ?? string.Empty), actual, pointNameMap, remappedNames, countsByOp, applied);
                        break;
                    case "add_frame":
                        RecordFrameCreated(step, Name(step.Operation.Name ?? string.Empty), actual, frameNameMap, remappedNames, countsByOp, applied);
                        break;
                    case "add_area":
                        RecordAreaCreated(step, Name(step.Operation.Name ?? string.Empty), actual, areaNameMap, remappedNames, countsByOp, applied);
                        break;
                    case "assign_restraint":
                        applied.Add(new BatchAppliedStep(step.OriginalIndex, step.NormalizedOp, actual));
                        countsByOp[step.NormalizedOp] = countsByOp.TryGetValue(step.NormalizedOp, out var existing) ? existing + 1 : 1;
                        break;
                }

                mutatedCount++;
            }

            var failedExecIdx = startIndex + partial.FailedItemIndex;
            var failedStep = steps[failedExecIdx];

            if (partial.InnerException is EtabsMcpException emex && emex.Code == ErrorCode.UncertainMutationState)
            {
                if (mutatedCount > 0)
                {
                    session.MarkModelMutated();
                }

                throw new EtabsMcpException(
                    ErrorCode.UncertainMutationState,
                    $"Batch step {failedStep.OriginalIndex} ('{failedStep.NormalizedOp}') timed out or was cancelled while executing in COM after {applied.Count} prior step(s) completed. Its completion state is indeterminate; reconcile model state before retrying.",
                    emex);
            }

            if (mutatedCount > 0)
            {
                session.MarkModelMutated();
            }

            var (_, safeMessage) = SafeErrorMessages.FromException(partial.InnerException ?? partial);
            var status = mutatedCount == 0
                ? BatchExecutionStatus.FailedBeforeMutation
                : BatchExecutionStatus.PartialMutation;
            return (mutatedCount, new BatchModelCreationResult(
                status,
                totalInputOperations,
                applied.Count,
                FailedStepIndex: failedStep.OriginalIndex,
                FailedExecutionIndex: failedExecIdx,
                FailedOp: failedStep.NormalizedOp,
                Error: safeMessage,
                AppliedSteps: applied.Count > 0 ? applied : null,
                ExpandedCount: steps.Count,
                CountsByOp: countsByOp.Count > 0 ? countsByOp : null,
                RemappedNames: remappedNames.Count > 0 ? remappedNames : null,
                ReusedExistingDefaults: reusedExistingDefaults.Count > 0 ? reusedExistingDefaults : null));
        }
        catch (EtabsMcpException exception) when (exception.Code == ErrorCode.UncertainMutationState)
        {
            if (mutatedCount > 0)
            {
                session.MarkModelMutated();
            }

            var step = steps[startIndex];
            throw new EtabsMcpException(
                ErrorCode.UncertainMutationState,
                $"Batch step {step.OriginalIndex} ('{step.NormalizedOp}') timed out or was cancelled while executing in COM after {applied.Count} prior step(s) completed. Its completion state is indeterminate; reconcile model state before retrying.",
                exception);
        }
        catch (Exception exception)
        {
            if (mutatedCount > 0)
            {
                session.MarkModelMutated();
            }

            var step = steps[startIndex];
            var (_, safeMessage) = SafeErrorMessages.FromException(exception);
            var status = mutatedCount == 0
                ? BatchExecutionStatus.FailedBeforeMutation
                : BatchExecutionStatus.PartialMutation;
            return (mutatedCount, new BatchModelCreationResult(
                status,
                totalInputOperations,
                applied.Count,
                FailedStepIndex: step.OriginalIndex,
                FailedExecutionIndex: startIndex,
                FailedOp: step.NormalizedOp,
                Error: safeMessage,
                AppliedSteps: applied.Count > 0 ? applied : null,
                ExpandedCount: steps.Count,
                CountsByOp: countsByOp.Count > 0 ? countsByOp : null,
                RemappedNames: remappedNames.Count > 0 ? remappedNames : null,
                ReusedExistingDefaults: reusedExistingDefaults.Count > 0 ? reusedExistingDefaults : null));
        }
    }

    private void RecordPointCreated(
        BatchStep step,
        string requestedName,
        string actualName,
        Dictionary<string, string> pointNameMap,
        Dictionary<string, string> remappedNames,
        Dictionary<string, int> countsByOp,
        List<BatchAppliedStep> applied)
    {
        knownPoints.Add(requestedName);
        knownPoints.Add(actualName);
        pointNameMap[requestedName] = actualName;
        if (!string.Equals(requestedName, actualName, StringComparison.OrdinalIgnoreCase))
        {
            remappedNames[requestedName] = actualName;
        }

        applied.Add(new BatchAppliedStep(step.OriginalIndex, step.NormalizedOp, actualName));
        countsByOp[step.NormalizedOp] = countsByOp.TryGetValue(step.NormalizedOp, out var existing) ? existing + 1 : 1;
    }

    private void RecordFrameCreated(
        BatchStep step,
        string requestedName,
        string actualName,
        Dictionary<string, string> frameNameMap,
        Dictionary<string, string> remappedNames,
        Dictionary<string, int> countsByOp,
        List<BatchAppliedStep> applied)
    {
        knownFrames.Add(requestedName);
        knownFrames.Add(actualName);
        frameNameMap[requestedName] = actualName;
        if (!string.Equals(requestedName, actualName, StringComparison.OrdinalIgnoreCase))
        {
            remappedNames[requestedName] = actualName;
        }

        applied.Add(new BatchAppliedStep(step.OriginalIndex, step.NormalizedOp, actualName));
        countsByOp[step.NormalizedOp] = countsByOp.TryGetValue(step.NormalizedOp, out var existing) ? existing + 1 : 1;
    }

    private void RecordAreaCreated(
        BatchStep step,
        string requestedName,
        string actualName,
        Dictionary<string, string> areaNameMap,
        Dictionary<string, string> remappedNames,
        Dictionary<string, int> countsByOp,
        List<BatchAppliedStep> applied)
    {
        knownAreas.Add(requestedName);
        knownAreas.Add(actualName);
        areaNameMap[requestedName] = actualName;
        if (!string.Equals(requestedName, actualName, StringComparison.OrdinalIgnoreCase))
        {
            remappedNames[requestedName] = actualName;
        }

        applied.Add(new BatchAppliedStep(step.OriginalIndex, step.NormalizedOp, actualName));
        countsByOp[step.NormalizedOp] = countsByOp.TryGetValue(step.NormalizedOp, out var existing) ? existing + 1 : 1;
    }

    private static string ResolveMappedName(string name, Dictionary<string, string> map) =>
        map.TryGetValue(name, out var mapped) ? mapped : name;
}
