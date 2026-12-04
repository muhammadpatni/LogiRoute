using LogiRoute.Models;

namespace LogiRoute.Algorithms
{
    public class GlobalWarehouseAllocator
    {
        private class DPState
        {
            public long[] WarehouseUsage { get; set; } = Array.Empty<long>();
            public long[] CompanyUsage { get; set; } = Array.Empty<long>();
            public int[] Assignments { get; set; } = Array.Empty<int>();
            public int AllocatedCount { get; set; }
            public long TotalWeight { get; set; }
            public long TotalVolume { get; set; }
        }

        public (
            bool Success,
            string Message,
            Dictionary<int, int> ProductWarehouseMap,
            List<int> UnallocatedProductIds,
            List<RelocationDetail> Relocations,
            Dictionary<int, List<int>> TruckWarehouses,
            Dictionary<int, List<RelocationDetail>> TruckRelocations,
            Dictionary<string, double> ShortestDistances,
            Dictionary<int, (List<int> Route, double Distance)> TruckRoutes,
            long GeneratedTransitions,
            int MaxStatesInLayer,
            decimal WeightUtilizationPercent,
            decimal VolumeUtilizationPercent,
            decimal BalancedUtilizationPercent
        ) AllocateWithRelocationAndRouting(
            OptimizationResult optimizationResult,
            List<LogiRoute.Models.Warehouse> warehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            List<WarehouseInventory> inventory,
            List<Product> allProducts,
            Dictionary<(int FromWarehouseID, int ToWarehouseID), double>? edgeDistances = null,
            long maxStatesPerLayer = 250000)
        {
            var emptyTruckRoutes = new Dictionary<int, (List<int> Route, double Distance)>();
            var emptyTruckWarehouses = new Dictionary<int, List<int>>();
            var emptyTruckRelocations = new Dictionary<int, List<RelocationDetail>>();
            var emptyDistances = new Dictionary<string, double>();

            (bool, string, Dictionary<int, int>, List<int>, List<RelocationDetail>,
                Dictionary<int, List<int>>, Dictionary<int, List<RelocationDetail>>,
                Dictionary<string, double>, Dictionary<int, (List<int>, double)>,
                long, int, decimal, decimal, decimal) Fail(string msg) =>
                (false, msg, new(), new(), new(), emptyTruckWarehouses, emptyTruckRelocations,
                    emptyDistances, emptyTruckRoutes, 0, 0, 0, 0, 0);

            if (optimizationResult == null || !optimizationResult.Success)
                return Fail("Container optimization was unsuccessful.");

            if (optimizationResult.Trucks == null || optimizationResult.Trucks.Count == 0)
                return Fail("Container optimizer returned no truck data.");

            if (warehouses == null || warehouses.Count == 0)
                return Fail("No selected warehouses were provided.");

            if (companyAllocations == null || inventory == null || allProducts == null)
                return Fail("Required warehouse allocation data is missing.");

            if (maxStatesPerLayer < 1)
                return Fail("MaxStatesPerLayer must be greater than zero.");

            if (warehouses.Any(x => x.MaxWeight < 0 || x.MaxVolume < 0))
                return Fail("Warehouse capacity cannot be negative.");

            if (warehouses.Select(x => x.WarehouseID).Distinct().Count() != warehouses.Count)
                return Fail("Duplicate WarehouseID found.");

            if (allProducts.Select(x => x.ProductID).Distinct().Count() != allProducts.Count)
                return Fail("Duplicate ProductID found in Products data.");

            var warehouseMap = warehouses.ToDictionary(x => x.WarehouseID);
            var productMap = allProducts.ToDictionary(x => x.ProductID);

            companyAllocations = companyAllocations
                .Where(x => warehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            inventory = inventory
                .Where(x => warehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            if (companyAllocations.Any(x => x.WeightAllocation < 0 || x.VolumeAllocation < 0))
                return Fail("Company allocation capacity cannot be negative.");

            if (companyAllocations.Select(x => (x.WarehouseID, x.CompanyID)).Distinct().Count()
                != companyAllocations.Count)
                return Fail("Duplicate warehouse and company allocation found.");

            var allocationMap = companyAllocations.ToDictionary(x => (x.WarehouseID, x.CompanyID));

            // Validate total company allocations against warehouse capacity
            foreach (var warehouse in warehouses)
            {
                long allocatedWeight = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.WeightAllocation);

                long allocatedVolume = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.VolumeAllocation);

                if (allocatedWeight > warehouse.MaxWeight || allocatedVolume > warehouse.MaxVolume)
                {
                    return Fail($"Company allocations exceed Warehouse {warehouse.WarehouseID}'s total capacity.");
                }
            }

            // Clone working inventory & truck remaining capacities for relocation
            var workingInventory = inventory.Select(x => new WarehouseInventory
            {
                WarehouseID = x.WarehouseID,
                ProductID = x.ProductID,
                CompanyID = x.CompanyID,
                Quantity = x.Quantity
            }).ToList();

            // Remaining capacity available in trucks after unloading incoming products
            var truckRemaining = optimizationResult.Trucks.ToDictionary(
                t => t.TruckID,
                t => (
                    Weight: (long)Math.Max(0, t.MaxWeight - t.UsedWeight),
                    Volume: (long)Math.Max(0, t.MaxVolume - t.UsedVolume)
                )
            );

            // Collect incoming products with their source TruckID
            var incomingList = new List<(
                int ProductID,
                int CompanyID,
                int Weight,
                int Volume,
                int TruckID,
                bool IsMandatory,
                decimal Value
            )>();

            foreach (var truck in optimizationResult.Trucks)
            {
                if (truck.Products == null) continue;
                foreach (var p in truck.Products)
                {
                    if (!productMap.TryGetValue(p.ProductID, out var masterProd))
                        return Fail($"Product {p.ProductID} was not found in Products data.");

                    if (masterProd.Weight < 0 || masterProd.Volume < 0)
                        return Fail($"Invalid dimensions for Product {p.ProductID}.");

                    int compId = masterProd.CompanyID;
                    incomingList.Add((
                        masterProd.ProductID,
                        compId,
                        masterProd.Weight,
                        masterProd.Volume,
                        truck.TruckID,
                        p.IsMandatory,
                        p.Value > 0 ? p.Value : masterProd.Value
                    ));
                }
            }

            // Compute Floyd-Warshall all-pairs shortest paths
            var fw = ComputeFloydWarshall(warehouses, edgeDistances);

            // Helper to compute current warehouse and company usage
            (Dictionary<int, (long W, long V)> whUsage, Dictionary<(int WId, int CId), (long W, long V)> compUsage)
                ComputeUsage(List<WarehouseInventory> inv)
            {
                var wU = warehouses.ToDictionary(w => w.WarehouseID, w => (W: 0L, V: 0L));
                var cU = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), a => (W: 0L, V: 0L));

                foreach (var item in inv)
                {
                    if (item.Quantity <= 0 || !productMap.TryGetValue(item.ProductID, out var prod)) continue;
                    long wt = (long)prod.Weight * item.Quantity;
                    long vol = (long)prod.Volume * item.Quantity;

                    if (wU.ContainsKey(item.WarehouseID))
                        wU[item.WarehouseID] = (wU[item.WarehouseID].W + wt, wU[item.WarehouseID].V + vol);

                    var key = (item.WarehouseID, prod.CompanyID);
                    if (cU.ContainsKey(key))
                        cU[key] = (cU[key].W + wt, cU[key].V + vol);
                }
                return (wU, cU);
            }

            // Relocation phase: if a company lacks space/allocation for an incoming product,
            // shift existing inventory of that company to other warehouses using truck capacity & shortest paths.
            var relocations = new List<RelocationDetail>();

            foreach (var inc in incomingList)
            {
                var (wU, cU) = ComputeUsage(workingInventory);

                bool fitsSomewhere = warehouses.Any(w =>
                {
                    var key = (w.WarehouseID, inc.CompanyID);
                    if (!allocationMap.TryGetValue(key, out var alloc)) return false;
                    var curC = cU[key];
                    var curW = wU[w.WarehouseID];
                    return curC.W + inc.Weight <= alloc.WeightAllocation &&
                           curC.V + inc.Volume <= alloc.VolumeAllocation &&
                           curW.W + inc.Weight <= w.MaxWeight &&
                           curW.V + inc.Volume <= w.MaxVolume;
                });

                if (fitsSomewhere) continue;

                bool freedSpace = false;

                var candidateSources = warehouses
                    .Where(w => allocationMap.ContainsKey((w.WarehouseID, inc.CompanyID)))
                    .ToList();

                foreach (var sourceWh in candidateSources)
                {
                    var sourceKey = (sourceWh.WarehouseID, inc.CompanyID);
                    var sourceAlloc = allocationMap[sourceKey];

                    var movableItems = workingInventory
                        .Where(x => x.WarehouseID == sourceWh.WarehouseID &&
                                    x.CompanyID == inc.CompanyID &&
                                    x.Quantity > 0)
                        .OrderByDescending(x => (long)productMap[x.ProductID].Weight + productMap[x.ProductID].Volume)
                        .ToList();

                    foreach (var item in movableItems)
                    {
                        var prod = productMap[item.ProductID];
                        if (prod.Weight <= 0 && prod.Volume <= 0) continue;

                        var (curDestW, curDestC) = ComputeUsage(workingInventory);

                        // All possible destination warehouses where this product & company can fit
                        var possibleDestinations = warehouses
                            .Where(dest => dest.WarehouseID != sourceWh.WarehouseID)
                            .Where(dest =>
                            {
                                var destKey = (dest.WarehouseID, inc.CompanyID);
                                if (!allocationMap.TryGetValue(destKey, out var destAlloc)) return false;
                                var dW = curDestW[dest.WarehouseID];
                                var dC = curDestC[destKey];
                                return dC.W + prod.Weight <= destAlloc.WeightAllocation &&
                                       dC.V + prod.Volume <= destAlloc.VolumeAllocation &&
                                       dW.W + prod.Weight <= dest.MaxWeight &&
                                       dW.V + prod.Volume <= dest.MaxVolume;
                            })
                            .Select(dest => new
                            {
                                Warehouse = dest,
                                Cost = fw.GetDistance(sourceWh.WarehouseID, dest.WarehouseID),
                                Path = fw.GetPath(sourceWh.WarehouseID, dest.WarehouseID)
                            })
                            .Where(x => !double.IsPositiveInfinity(x.Cost))
                            .OrderBy(x => x.Cost)
                            .ToList();

                        if (possibleDestinations.Count == 0) continue;

                        var possibleIds = possibleDestinations.Select(x => x.Warehouse.WarehouseID).ToList();

                        long needW = Math.Max(0, (cU[sourceKey].W + inc.Weight) - sourceAlloc.WeightAllocation);
                        long needV = Math.Max(0, (cU[sourceKey].V + inc.Volume) - sourceAlloc.VolumeAllocation);
                        long whNeedW = Math.Max(0, (wU[sourceWh.WarehouseID].W + inc.Weight) - sourceWh.MaxWeight);
                        long whNeedV = Math.Max(0, (wU[sourceWh.WarehouseID].V + inc.Volume) - sourceWh.MaxVolume);

                        long reqQty = 1;
                        if (prod.Weight > 0) reqQty = Math.Max(reqQty, (Math.Max(needW, whNeedW) + prod.Weight - 1) / prod.Weight);
                        if (prod.Volume > 0) reqQty = Math.Max(reqQty, (Math.Max(needV, whNeedV) + prod.Volume - 1) / prod.Volume);
                        reqQty = Math.Min(reqQty, item.Quantity);

                        // Pick shortest-path destination first
                        var chosen = possibleDestinations.First();
                        var destAllocChosen = allocationMap[(chosen.Warehouse.WarehouseID, inc.CompanyID)];
                        var destWUsed = curDestW[chosen.Warehouse.WarehouseID];
                        var destCUsed = curDestC[(chosen.Warehouse.WarehouseID, inc.CompanyID)];

                        long maxByDestW = prod.Weight > 0
                            ? Math.Min(destAllocChosen.WeightAllocation - destCUsed.W, chosen.Warehouse.MaxWeight - destWUsed.W) / prod.Weight
                            : reqQty;
                        long maxByDestV = prod.Volume > 0
                            ? Math.Min(destAllocChosen.VolumeAllocation - destCUsed.V, chosen.Warehouse.MaxVolume - destWUsed.V) / prod.Volume
                            : reqQty;

                        int qtyToMove = (int)Math.Min(reqQty, Math.Min(maxByDestW, maxByDestV));
                        if (qtyToMove <= 0) continue;

                        long moveWeight = (long)prod.Weight * qtyToMove;
                        long moveVolume = (long)prod.Volume * qtyToMove;

                        // Truck constraint: if a truck already used capacity in relocation,
                        // another relocation can only use it if enough remaining capacity exists.
                        var assignedTruck = optimizationResult.Trucks.FirstOrDefault(t =>
                            truckRemaining.TryGetValue(t.TruckID, out var rem) &&
                            rem.Weight >= moveWeight &&
                            rem.Volume >= moveVolume);

                        if (assignedTruck == null)
                            continue;

                        var remCap = truckRemaining[assignedTruck.TruckID];
                        truckRemaining[assignedTruck.TruckID] = (
                            remCap.Weight - moveWeight,
                            remCap.Volume - moveVolume
                        );

                        item.Quantity -= qtyToMove;
                        var destItem = workingInventory.FirstOrDefault(x =>
                            x.WarehouseID == chosen.Warehouse.WarehouseID &&
                            x.ProductID == item.ProductID &&
                            x.CompanyID == inc.CompanyID);

                        if (destItem == null)
                        {
                            workingInventory.Add(new WarehouseInventory
                            {
                                WarehouseID = chosen.Warehouse.WarehouseID,
                                ProductID = item.ProductID,
                                CompanyID = inc.CompanyID,
                                Quantity = qtyToMove
                            });
                        }
                        else
                        {
                            destItem.Quantity += qtyToMove;
                        }

                        relocations.Add(new RelocationDetail
                        {
                            ProductID = prod.ProductID,
                            ProductName = prod.ProductName,
                            CompanyID = inc.CompanyID,
                            Weight = prod.Weight,
                            Volume = prod.Volume,
                            Value = prod.Value,
                            Quantity = qtyToMove,
                            SourceWarehouseID = sourceWh.WarehouseID,
                            DestinationWarehouseID = chosen.Warehouse.WarehouseID,
                            PossibleDestinationWarehouseIDs = possibleIds,
                            TruckID = assignedTruck.TruckID,
                            ShortestPathCost = Math.Round(chosen.Cost, 2),
                            PathWarehouseIDs = chosen.Path
                        });

                        var updatedUsage = ComputeUsage(workingInventory);
                        wU = updatedUsage.whUsage;
                        cU = updatedUsage.compUsage;

                        if (cU[sourceKey].W + inc.Weight <= sourceAlloc.WeightAllocation &&
                            cU[sourceKey].V + inc.Volume <= sourceAlloc.VolumeAllocation &&
                            wU[sourceWh.WarehouseID].W + inc.Weight <= sourceWh.MaxWeight &&
                            wU[sourceWh.WarehouseID].V + inc.Volume <= sourceWh.MaxVolume)
                        {
                            freedSpace = true;
                            break;
                        }
                    }

                    if (freedSpace) break;
                }

                if (!freedSpace && inc.IsMandatory)
                {
                    return Fail(
                        $"Koi possible allocation available nahi hai: Mandatory product {inc.ProductID} (Company {inc.CompanyID}) ke liye warehouse ya relocation capacity mojood nahi hai."
                    );
                }
            }

            // Bottom-Up Sparse Multi-Dimensional DP over incoming products
            var wIndexMap = new Dictionary<int, int>();
            for (int i = 0; i < warehouses.Count; i++) wIndexMap[warehouses[i].WarehouseID] = i;

            var cIndexMap = new Dictionary<(int, int), int>();
            for (int i = 0; i < companyAllocations.Count; i++)
                cIndexMap[(companyAllocations[i].WarehouseID, companyAllocations[i].CompanyID)] = i;

            var (initWMap, initCMap) = ComputeUsage(workingInventory);

            long[] initWhArr = new long[warehouses.Count * 2];
            long initTotalW = 0, initTotalV = 0;
            for (int i = 0; i < warehouses.Count; i++)
            {
                var u = initWMap[warehouses[i].WarehouseID];
                initWhArr[i * 2] = u.W;
                initWhArr[i * 2 + 1] = u.V;
                initTotalW += u.W;
                initTotalV += u.V;
            }

            long[] initCompArr = new long[companyAllocations.Count * 2];
            for (int i = 0; i < companyAllocations.Count; i++)
            {
                var a = companyAllocations[i];
                var u = initCMap[(a.WarehouseID, a.CompanyID)];
                initCompArr[i * 2] = u.W;
                initCompArr[i * 2 + 1] = u.V;
            }

            var initialState = new DPState
            {
                WarehouseUsage = initWhArr,
                CompanyUsage = initCompArr,
                Assignments = Array.Empty<int>(),
                AllocatedCount = 0,
                TotalWeight = initTotalW,
                TotalVolume = initTotalV
            };

            var currentLayer = new Dictionary<string, DPState>
            {
                [CreateStateKey(initialState)] = initialState
            };

            long generatedTransitions = 0;
            int maxStatesInLayer = 1;

            for (int idx = 0; idx < incomingList.Count; idx++)
            {
                var prod = incomingList[idx];
                var nextLayer = new Dictionary<string, DPState>();

                foreach (var state in currentLayer.Values)
                {
                    if (!prod.IsMandatory)
                    {
                        var skipState = CreateNextState(state, -1, prod.Weight, prod.Volume, false);
                        AddState(nextLayer, skipState);
                        generatedTransitions++;
                    }

                    foreach (var wh in warehouses)
                    {
                        var compKey = (wh.WarehouseID, prod.CompanyID);
                        if (!cIndexMap.TryGetValue(compKey, out int cIdx)) continue;

                        int wIdx = wIndexMap[wh.WarehouseID];
                        var alloc = allocationMap[compKey];

                        long newCW = state.CompanyUsage[cIdx * 2] + prod.Weight;
                        long newCV = state.CompanyUsage[cIdx * 2 + 1] + prod.Volume;
                        long newWW = state.WarehouseUsage[wIdx * 2] + prod.Weight;
                        long newWV = state.WarehouseUsage[wIdx * 2 + 1] + prod.Volume;

                        if (newCW > alloc.WeightAllocation || newCV > alloc.VolumeAllocation) continue;
                        if (newWW > wh.MaxWeight || newWV > wh.MaxVolume) continue;

                        var allocState = CreateNextState(state, wh.WarehouseID, prod.Weight, prod.Volume, true);
                        allocState.WarehouseUsage[wIdx * 2] = newWW;
                        allocState.WarehouseUsage[wIdx * 2 + 1] = newWV;
                        allocState.CompanyUsage[cIdx * 2] = newCW;
                        allocState.CompanyUsage[cIdx * 2 + 1] = newCV;

                        AddState(nextLayer, allocState);
                        generatedTransitions++;
                    }
                }

                if (nextLayer.Count == 0)
                {
                    return Fail(
                        $"Koi possible allocation available nahi hai: Product {prod.ProductID} ke liye valid DP state generate nahi ho saki."
                    );
                }

                if (nextLayer.Count > maxStatesPerLayer)
                {
                    return Fail($"DP state limit exceeded at Product {prod.ProductID}.");
                }

                currentLayer = nextLayer;
                maxStatesInLayer = Math.Max(maxStatesInLayer, currentLayer.Count);
            }

            long totalWhWeightCap = warehouses.Sum(x => (long)x.MaxWeight);
            long totalWhVolumeCap = warehouses.Sum(x => (long)x.MaxVolume);

            DPState? bestState = null;
            foreach (var st in currentLayer.Values)
            {
                if (bestState == null || IsBetterState(st, bestState, totalWhWeightCap, totalWhVolumeCap))
                    bestState = st;
            }

            if (bestState == null)
                return Fail("Koi possible allocation available nahi hai.");

            var productWarehouseMap = new Dictionary<int, int>();
            var unallocatedIds = new List<int>();
            var truckWarehouses = optimizationResult.Trucks.ToDictionary(t => t.TruckID, _ => new List<int>());

            for (int i = 0; i < incomingList.Count; i++)
            {
                int whId = bestState.Assignments[i];
                int pId = incomingList[i].ProductID;
                int tId = incomingList[i].TruckID;

                if (whId == -1)
                {
                    if (incomingList[i].IsMandatory)
                        return Fail($"Koi possible allocation available nahi hai: Mandatory product {pId} allocate nahi ho saka.");
                    unallocatedIds.Add(pId);
                }
                else
                {
                    productWarehouseMap[pId] = whId;
                    if (!truckWarehouses[tId].Contains(whId))
                        truckWarehouses[tId].Add(whId);
                }
            }

            var truckRelocations = relocations
                .GroupBy(r => r.TruckID)
                .ToDictionary(g => g.Key, g => g.ToList());

            var truckRoutes = new Dictionary<int, (List<int> Route, double Distance)>();
            foreach (var truck in optimizationResult.Trucks)
            {
                var stops = new List<int>();
                stops.AddRange(truckWarehouses[truck.TruckID]);

                if (truckRelocations.TryGetValue(truck.TruckID, out var tRels))
                {
                    foreach (var r in tRels)
                    {
                        if (!stops.Contains(r.SourceWarehouseID)) stops.Add(r.SourceWarehouseID);
                        if (!stops.Contains(r.DestinationWarehouseID)) stops.Add(r.DestinationWarehouseID);
                    }
                }

                var (route, dist) = fw.BuildShortestTour(stops);
                truckRoutes[truck.TruckID] = (route, dist);
            }

            decimal weightUtil = totalWhWeightCap == 0 ? 0 : (decimal)bestState.TotalWeight / totalWhWeightCap * 100;
            decimal volumeUtil = totalWhVolumeCap == 0 ? 0 : (decimal)bestState.TotalVolume / totalWhVolumeCap * 100;
            decimal balancedUtil = Math.Min(weightUtil, volumeUtil);

            string msg = unallocatedIds.Count == 0
                ? "All products allocated, relocated (where needed), and shortest routes computed successfully."
                : $"{productWarehouseMap.Count} products allocated. {unallocatedIds.Count} optional products unallocated.";

            return (
                true,
                msg,
                productWarehouseMap,
                unallocatedIds,
                relocations,
                truckWarehouses,
                truckRelocations,
                fw.AllPairDistances,
                truckRoutes,
                generatedTransitions,
                maxStatesInLayer,
                Math.Round(weightUtil, 2),
                Math.Round(volumeUtil, 2),
                Math.Round(balancedUtil, 2)
            );
        }

        private static FloydWarshallGraph ComputeFloydWarshall(
            List<LogiRoute.Models.Warehouse> warehouses,
            Dictionary<(int FromWarehouseID, int ToWarehouseID), double>? edgeDistances)
        {
            var graphNodes = warehouses
                .Select(w => new LogiRoute.Models.Warehouse
                {
                    WarehouseID = w.WarehouseID,
                    WarehouseName = w.WarehouseName,
                    MaxWeight = w.MaxWeight,
                    MaxVolume = w.MaxVolume
                })
                .ToList();

            var existingIds = graphNodes.Select(w => w.WarehouseID).ToHashSet();

            if (edgeDistances != null)
            {
                foreach (var edge in edgeDistances.Keys)
                {
                    if (existingIds.Add(edge.FromWarehouseID))
                        graphNodes.Add(new LogiRoute.Models.Warehouse { WarehouseID = edge.FromWarehouseID });

                    if (existingIds.Add(edge.ToWarehouseID))
                        graphNodes.Add(new LogiRoute.Models.Warehouse { WarehouseID = edge.ToWarehouseID });
                }
            }

            int n = graphNodes.Count;
            double[,] dist = new double[n, n];
            int[,] next = new int[n, n];

            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    if (i == j)
                    {
                        dist[i, j] = 0;
                        next[i, j] = j;
                    }
                    else
                    {
                        var key = (graphNodes[i].WarehouseID, graphNodes[j].WarehouseID);
                        if (edgeDistances != null && edgeDistances.TryGetValue(key, out double d))
                        {
                            dist[i, j] = d;
                            next[i, j] = j;
                        }
                        else
                        {
                            dist[i, j] = double.PositiveInfinity;
                            next[i, j] = -1;
                        }
                    }
                }
            }

            for (int k = 0; k < n; k++)
            {
                for (int i = 0; i < n; i++)
                {
                    if (double.IsPositiveInfinity(dist[i, k])) continue;
                    for (int j = 0; j < n; j++)
                    {
                        if (double.IsPositiveInfinity(dist[k, j])) continue;
                        if (dist[i, k] + dist[k, j] < dist[i, j])
                        {
                            dist[i, j] = dist[i, k] + dist[k, j];
                            next[i, j] = next[i, k];
                        }
                    }
                }
            }

            return new FloydWarshallGraph(graphNodes, dist, next);
        }

        private class FloydWarshallGraph
        {
            private readonly List<LogiRoute.Models.Warehouse> _warehouses;
            private readonly Dictionary<int, int> _idToIdx;
            private readonly double[,] _dist;
            private readonly int[,] _next;
            public Dictionary<string, double> AllPairDistances { get; } = new();

            public FloydWarshallGraph(List<LogiRoute.Models.Warehouse> warehouses, double[,] dist, int[,] next)
            {
                _warehouses = warehouses;
                _dist = dist;
                _next = next;
                _idToIdx = new Dictionary<int, int>();
                for (int i = 0; i < warehouses.Count; i++)
                    _idToIdx[warehouses[i].WarehouseID] = i;

                for (int i = 0; i < warehouses.Count; i++)
                {
                    for (int j = 0; j < warehouses.Count; j++)
                    {
                        if (!double.IsPositiveInfinity(_dist[i, j]))
                        {
                            AllPairDistances[$"{warehouses[i].WarehouseID}->{warehouses[j].WarehouseID}"] =
                                Math.Round(_dist[i, j], 2);
                        }
                    }
                }
            }

            public double GetDistance(int fromId, int toId)
            {
                if (!_idToIdx.TryGetValue(fromId, out int i) || !_idToIdx.TryGetValue(toId, out int j))
                    return double.PositiveInfinity;
                return _dist[i, j];
            }

            public List<int> GetPath(int fromId, int toId)
            {
                var path = new List<int>();
                if (!_idToIdx.TryGetValue(fromId, out int u) || !_idToIdx.TryGetValue(toId, out int v))
                    return path;
                if (double.IsPositiveInfinity(_dist[u, v])) return path;

                path.Add(_warehouses[u].WarehouseID);
                while (u != v)
                {
                    u = _next[u, v];
                    path.Add(_warehouses[u].WarehouseID);
                }
                return path;
            }

            public (List<int> Route, double Distance) BuildShortestTour(List<int> stops)
            {
                if (stops == null || stops.Count == 0)
                    return (new List<int>(), 0);

                var remaining = new List<int>(stops);
                var fullRoute = new List<int> { remaining[0] };
                int current = remaining[0];
                remaining.RemoveAt(0);
                double totalDist = 0;

                while (remaining.Count > 0)
                {
                    int bestNext = remaining
                        .OrderBy(nxt => GetDistance(current, nxt))
                        .First();

                    double legDist = GetDistance(current, bestNext);
                    if (!double.IsPositiveInfinity(legDist))
                    {
                        var leg = GetPath(current, bestNext);
                        totalDist += legDist;
                        for (int i = 1; i < leg.Count; i++)
                            fullRoute.Add(leg[i]);
                    }
                    else
                    {
                        fullRoute.Add(bestNext);
                    }

                    current = bestNext;
                    remaining.Remove(bestNext);
                }

                return (fullRoute, Math.Round(totalDist, 2));
            }
        }

        private static DPState CreateNextState(DPState previous, int warehouseID, int weight, int volume, bool allocated)
        {
            var assignments = new int[previous.Assignments.Length + 1];
            Array.Copy(previous.Assignments, assignments, previous.Assignments.Length);
            assignments[^1] = warehouseID;

            return new DPState
            {
                WarehouseUsage = (long[])previous.WarehouseUsage.Clone(),
                CompanyUsage = (long[])previous.CompanyUsage.Clone(),
                Assignments = assignments,
                AllocatedCount = previous.AllocatedCount + (allocated ? 1 : 0),
                TotalWeight = previous.TotalWeight + (allocated ? weight : 0),
                TotalVolume = previous.TotalVolume + (allocated ? volume : 0)
            };
        }

        private static void AddState(Dictionary<string, DPState> layer, DPState state)
        {
            string key = CreateStateKey(state);
            if (!layer.TryGetValue(key, out var existing))
            {
                layer.Add(key, state);
                return;
            }
            if (state.AllocatedCount > existing.AllocatedCount)
                layer[key] = state;
        }

        private static string CreateStateKey(DPState state) =>
            string.Join(",", state.WarehouseUsage) + "|" + string.Join(",", state.CompanyUsage);

        private static bool IsBetterState(DPState candidate, DPState current, long totalWCap, long totalVCap)
        {
            if (candidate.AllocatedCount != current.AllocatedCount)
                return candidate.AllocatedCount > current.AllocatedCount;

            decimal cW = totalWCap == 0 ? 0 : (decimal)candidate.TotalWeight / totalWCap;
            decimal cV = totalVCap == 0 ? 0 : (decimal)candidate.TotalVolume / totalVCap;
            decimal pW = totalWCap == 0 ? 0 : (decimal)current.TotalWeight / totalWCap;
            decimal pV = totalVCap == 0 ? 0 : (decimal)current.TotalVolume / totalVCap;

            decimal cBal = Math.Min(cW, cV);
            decimal pBal = Math.Min(pW, pV);
            if (cBal != pBal) return cBal > pBal;

            return (cW + cV) > (pW + pV);
        }
    }
}