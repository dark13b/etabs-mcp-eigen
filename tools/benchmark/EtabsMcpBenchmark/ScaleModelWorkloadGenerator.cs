namespace EtabsMcpBenchmark;

internal sealed record ScaleModelPlan(
    int TargetObjects,
    int Nx,
    int Ny,
    int Nz,
    int PointCount,
    int FrameCount,
    int TotalObjects,
    IReadOnlyList<Dictionary<string, object?>> BatchOperations,
    IReadOnlyList<(string Tool, Dictionary<string, object?> Args)> BaselineCalls);

internal static class ScaleModelWorkloadGenerator
{
    public const int MaxBatchSize = 200;

    /// <summary>
    /// Computes deterministic 3D structural frame grid dimensions (Nx x Ny x Nz)
    /// whose total structural object count (points + columns + X-beams + Y-beams)
    /// approximates the requested target tier (e.g. 100, 1000, 5000, 20000).
    /// </summary>
    public static (int Nx, int Ny, int Nz) ComputeGridDimensions(int targetObjects)
    {
        return targetObjects switch
        {
            <= 150 => (3, 3, 4),        // 36 pts + 27 cols + 36 beams = 99 objects
            <= 1500 => (7, 7, 6),       // 294 pts + 245 cols + 420 beams = 959 objects
            <= 7500 => (12, 12, 10),    // 1440 pts + 1296 cols + 2376 beams = 5112 objects
            _ => (18, 18, 17)           // 5508 pts + 5184 cols + 9792 beams = 20484 objects
        };
    }

    public static ScaleModelPlan BuildPlan(int targetObjects, int? maxBaselineObjects = null)
    {
        var (nx, ny, nz) = ComputeGridDimensions(targetObjects);
        var batchOps = new List<Dictionary<string, object?>>();
        var baselineCalls = new List<(string Tool, Dictionary<string, object?> Args)>();

        // 1) Definitions: material, sections, load pattern, load case
        batchOps.Add(new Dictionary<string, object?>
        {
            ["op"] = "add_material",
            ["name"] = "C30",
            ["type"] = "Concrete",
            ["values"] = new[] { 30_000_000.0, 0.2, 0.00001 }
        });
        batchOps.Add(new Dictionary<string, object?>
        {
            ["op"] = "add_frame_section",
            ["name"] = "COL400",
            ["ref"] = "C30",
            ["values"] = new[] { 0.4, 0.4 }
        });
        batchOps.Add(new Dictionary<string, object?>
        {
            ["op"] = "add_frame_section",
            ["name"] = "BM500",
            ["ref"] = "C30",
            ["values"] = new[] { 0.5, 0.3 }
        });
        batchOps.Add(new Dictionary<string, object?>
        {
            ["op"] = "add_load_pattern",
            ["name"] = "DEAD_BM",
            ["type"] = "Dead",
            ["values"] = new[] { 1.0 }
        });
        batchOps.Add(new Dictionary<string, object?>
        {
            ["op"] = "add_load_case",
            ["name"] = "DEAD_BM",
            ["ref"] = "DEAD_BM",
            ["values"] = new[] { 1.0 }
        });

        baselineCalls.Add(("add_material", new Dictionary<string, object?>
        {
            ["name"] = "C30",
            ["type"] = "Concrete",
            ["elasticModulusKnPerM2"] = 30_000_000.0,
            ["poissonRatio"] = 0.2,
            ["thermalCoefficientPerC"] = 0.00001
        }));
        baselineCalls.Add(("add_frame_section", new Dictionary<string, object?>
        {
            ["name"] = "COL400",
            ["material"] = "C30",
            ["depthMeters"] = 0.4,
            ["widthMeters"] = 0.4
        }));
        baselineCalls.Add(("add_frame_section", new Dictionary<string, object?>
        {
            ["name"] = "BM500",
            ["material"] = "C30",
            ["depthMeters"] = 0.5,
            ["widthMeters"] = 0.3
        }));
        baselineCalls.Add(("add_load_pattern", new Dictionary<string, object?>
        {
            ["name"] = "DEAD_BM",
            ["type"] = "Dead",
            ["selfWeightMultiplier"] = 1.0
        }));
        baselineCalls.Add(("add_load_case", new Dictionary<string, object?>
        {
            ["name"] = "DEAD_BM",
            ["loadPattern"] = "DEAD_BM",
            ["scaleFactor"] = 1.0
        }));

        // 2) Points (spacing 5m in X/Y, 3m story height in Z)
        var pointCount = 0;
        var baselineObjectBudget = maxBaselineObjects ?? int.MaxValue;
        var baselineObjectsEmitted = 0;
        var emittedBaselinePoints = new HashSet<string>(StringComparer.Ordinal);

        for (var iz = 0; iz < nz; iz++)
        {
            for (var iy = 0; iy < ny; iy++)
            {
                for (var ix = 0; ix < nx; ix++)
                {
                    var pName = PointName(ix, iy, iz);
                    var x = ix * 5.0;
                    var y = iy * 5.0;
                    var z = iz * 3.0;
                    pointCount++;

                    batchOps.Add(new Dictionary<string, object?>
                    {
                        ["op"] = "add_point",
                        ["name"] = pName,
                        ["values"] = new[] { x, y, z }
                    });

                    if (baselineObjectsEmitted < baselineObjectBudget)
                    {
                        baselineCalls.Add(("add_point", new Dictionary<string, object?>
                        {
                            ["name"] = pName,
                            ["xMeters"] = x,
                            ["yMeters"] = y,
                            ["zMeters"] = z
                        }));
                        emittedBaselinePoints.Add(pName);
                        baselineObjectsEmitted++;
                    }
                }
            }
        }

        // 3) Base restraints (iz == 0)
        for (var iy = 0; iy < ny; iy++)
        {
            for (var ix = 0; ix < nx; ix++)
            {
                var pName = PointName(ix, iy, 0);
                batchOps.Add(new Dictionary<string, object?>
                {
                    ["op"] = "assign_restraint",
                    ["target"] = pName,
                    ["flags"] = new[] { true, true, true, true, true, true }
                });
                if (emittedBaselinePoints.Contains(pName))
                {
                    baselineCalls.Add(("assign_restraint", new Dictionary<string, object?>
                    {
                        ["pointName"] = pName,
                        ["degreesOfFreedom"] = new[] { true, true, true, true, true, true }
                    }));
                }
            }
        }

        // 4) Columns and Beams
        var frameCount = 0;
        for (var iz = 1; iz < nz; iz++)
        {
            for (var iy = 0; iy < ny; iy++)
            {
                for (var ix = 0; ix < nx; ix++)
                {
                    // Vertical column
                    var pBot = PointName(ix, iy, iz - 1);
                    var pTop = PointName(ix, iy, iz);
                    var colName = $"C_{ix}_{iy}_{iz}";
                    frameCount++;
                    batchOps.Add(new Dictionary<string, object?>
                    {
                        ["op"] = "add_frame",
                        ["name"] = colName,
                        ["ref"] = "COL400",
                        ["names"] = new[] { pBot, pTop }
                    });
                    if (baselineObjectsEmitted < baselineObjectBudget
                        && emittedBaselinePoints.Contains(pBot)
                        && emittedBaselinePoints.Contains(pTop))
                    {
                        baselineCalls.Add(("add_frame", new Dictionary<string, object?>
                        {
                            ["name"] = colName,
                            ["startPoint"] = pBot,
                            ["endPoint"] = pTop,
                            ["section"] = "COL400"
                        }));
                        baselineObjectsEmitted++;
                    }

                    // X-beam
                    if (ix + 1 < nx)
                    {
                        var pNextX = PointName(ix + 1, iy, iz);
                        var bxName = $"BX_{ix}_{iy}_{iz}";
                        frameCount++;
                        batchOps.Add(new Dictionary<string, object?>
                        {
                            ["op"] = "add_frame",
                            ["name"] = bxName,
                            ["ref"] = "BM500",
                            ["names"] = new[] { pTop, pNextX }
                        });
                        if (baselineObjectsEmitted < baselineObjectBudget
                            && emittedBaselinePoints.Contains(pTop)
                            && emittedBaselinePoints.Contains(pNextX))
                        {
                            baselineCalls.Add(("add_frame", new Dictionary<string, object?>
                            {
                                ["name"] = bxName,
                                ["startPoint"] = pTop,
                                ["endPoint"] = pNextX,
                                ["section"] = "BM500"
                            }));
                            baselineObjectsEmitted++;
                        }
                    }

                    // Y-beam
                    if (iy + 1 < ny)
                    {
                        var pNextY = PointName(ix, iy + 1, iz);
                        var byName = $"BY_{ix}_{iy}_{iz}";
                        frameCount++;
                        batchOps.Add(new Dictionary<string, object?>
                        {
                            ["op"] = "add_frame",
                            ["name"] = byName,
                            ["ref"] = "BM500",
                            ["names"] = new[] { pTop, pNextY }
                        });
                        if (baselineObjectsEmitted < baselineObjectBudget
                            && emittedBaselinePoints.Contains(pTop)
                            && emittedBaselinePoints.Contains(pNextY))
                        {
                            baselineCalls.Add(("add_frame", new Dictionary<string, object?>
                            {
                                ["name"] = byName,
                                ["startPoint"] = pTop,
                                ["endPoint"] = pNextY,
                                ["section"] = "BM500"
                            }));
                            baselineObjectsEmitted++;
                        }
                    }
                }
            }
        }

        // 5) Representative gravity point loads on top story
        var topZ = nz - 1;
        for (var iy = 0; iy < ny; iy++)
        {
            for (var ix = 0; ix < nx; ix++)
            {
                var pTop = PointName(ix, iy, topZ);
                batchOps.Add(new Dictionary<string, object?>
                {
                    ["op"] = "assign_point_load",
                    ["target"] = pTop,
                    ["ref"] = "DEAD_BM",
                    ["values"] = new[] { 0.0, 0.0, -50.0, 0.0, 0.0, 0.0 },
                    ["flags"] = new[] { true }
                });
            }
        }

        return new ScaleModelPlan(
            targetObjects,
            nx,
            ny,
            nz,
            pointCount,
            frameCount,
            pointCount + frameCount,
            batchOps,
            baselineCalls);
    }

    public static IReadOnlyList<Dictionary<string, object?>[]> ChunkBatchOperations(
        IReadOnlyList<Dictionary<string, object?>> ops,
        int chunkSize = MaxBatchSize)
    {
        var chunks = new List<Dictionary<string, object?>[]>();
        for (var i = 0; i < ops.Count; i += chunkSize)
        {
            var count = Math.Min(chunkSize, ops.Count - i);
            var slice = new Dictionary<string, object?>[count];
            for (var j = 0; j < count; j++)
            {
                slice[j] = ops[i + j];
            }

            chunks.Add(slice);
        }

        return chunks;
    }

    public static IReadOnlyList<BulkApiCandidate> GetEtabsV22BulkApiAssessment() =>
    [
        new BulkApiCandidate(
            "ETABSv1.cPointObj",
            "GetAllPoints(ref int NumberNames, ref string[] MyName, ref double[] X, ref double[] Y, ref double[] Z, string csys)",
            "EtabsGateway.GeometryReader.ReadPointsAndRestraintsCore loops PointObj.GetCoordCartesian + PointObj.GetRestraint per point (1 + 2N COM calls).",
            "Reduces coordinate reads from N COM calls to 1 COM call (e.g., 5,508 -> 1 on ~20k tier). Restraints still require per-point or DatabaseTables 'Joint Assignments - Restraints'.",
            "Compare (X, Y, Z) per point name in active present units against PointObj.GetCoordCartesian within <=1e-9 m absolute tolerance across kN-m-C and kip-ft-F models.",
            true),
        new BulkApiCandidate(
            "ETABSv1.cFrameObj",
            "GetAllFrames(ref int NumberNames, ref string[] MyName, ref string[] PropName, ref string[] StoryName, ref string[] PointName1, ref string[] PointName2, ...)",
            "EtabsGateway.GeometryReader.ReadFramesCore loops FrameObj.GetPoints + FrameObj.GetSection per frame (1 + 2N COM calls).",
            "Reduces frame connectivity + assigned section reads from 2N+1 COM calls to 1 COM call (e.g., 29,953 -> 1 on ~20k tier). Note: SAuto auto-select name is not in GetAllFrames and needs DatabaseTables if required.",
            "Verify exact string parity of (Name, PointName1, PointName2, PropName) against FrameObj.GetPoints + FrameObj.GetSection on golden and multi-story models.",
            true),
        new BulkApiCandidate(
            "ETABSv1.cAreaObj",
            "GetAllAreas(ref int NumberNames, ref string[] MyName, ref eAreaDesignOrientation[] DesignOrientation, ref int NumberBoundaryPts, ref int[] PointDelimiter, ref string[] PointNames, ...)",
            "EtabsGateway.GeometryReader.ReadAreasCore loops AreaObj.GetPoints + AreaObj.GetProperty + AreaObj.GetLabelFromName per area (1 + 3N COM calls).",
            "Reduces boundary-point geometry reads from N COM calls to 1 COM call; pair with DatabaseTables 'Area Assignments - Section Properties' for property/story metadata.",
            "Verify exact ordered boundary PointNames per area via PointDelimiter slicing against AreaObj.GetPoints.",
            true),
        new BulkApiCandidate(
            "ETABSv1.cDatabaseTables",
            "GetTableForDisplayArray(string TableKey, ref string[] FieldKeyList, string GroupName, ref int TableVersion, ref string[] FieldsKeysIncluded, ref int NumberRecords, ref string[] TableData)",
            "Not yet used in EtabsGateway; geometry assignments and per-object analysis results currently iterate per object.",
            "Single COM call per table ('Element Forces - Frames', 'Joint Displacements', 'Joint Reactions', 'Joint Assignments - Restraints', 'Frame Assignments - Section Properties'), avoiding N-object COM round-trips.",
            "Verify unit scaling (DatabaseTables returns strings formatted in current display/present units), load-case selection via SetLoadCasesSelectedForDisplay, floating-point parse precision vs cAnalysisResults.FrameForce/JointDispl (relative tol <=1e-4, abs tol <=1e-6) and row-count/station completeness.",
            true),
        new BulkApiCandidate(
            "ETABSv1.cAnalysisResults",
            "FrameForce(groupName, eItemTypeElm.GroupElm, ...) / JointDispl(groupName, eItemTypeElm.GroupElm, ...)",
            "Multi-object result extraction calls FrameForce/JointDispl once per requested objectName inside a single STA queue dispatch.",
            "Passing GroupName='ALL' with eItemTypeElm.GroupElm extracts all objects in 1 COM call instead of K calls when K is large (filter/cap rows in managed memory).",
            "Compare per-station (P, V2, V3, T, M2, M3) and (U1..R3) arrays from GroupElm='ALL' filtered by Obj name against ObjectElm calls; expect bitwise/1e-12 double parity.",
            true)
    ];

    private static string PointName(int ix, int iy, int iz) => $"P_{ix}_{iy}_{iz}";
}
