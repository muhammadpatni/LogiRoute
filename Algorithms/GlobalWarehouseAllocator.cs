using LogiRoute.Models;
using System.Diagnostics;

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
            public int StrictQuotaCount { get; set; }
            public long TotalWeight { get; set; }
            public long TotalVolume { get; set; }
        }

        public (
            bool Success,
            string Message,
            Dictionary<int, int> ProductWarehouseMap,
            List<ProductWarehouseAssignment> WarehouseAllocations,
            List<int> UnallocatedProductIds,
            List<RelocationDetail> Relocations,
            Dictionary<int, List<int>> TruckWarehouses,
            Dictionary<int, List<RelocationDetail>> TruckRelocations,
            WarehouseOptimizationResult Analysis
        ) Allocate(
            OptimizationResult optimizationResult,
            List<Warehouse> warehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            List<WarehouseInventory> inventory,
            List<Product> allProducts,
            long maxStatesPerLayer = 250000,
            Dictionary<string, double>? shortestDistances = null,
            List<Warehouse>? relocationWarehouses = null)
        {
            var stopwatch = Stopwatch.StartNew();

            var emptyTruckWarehouses = new Dictionary<int, List<int>>();
            var emptyTruckRelocations = new Dictionary<int, List<RelocationDetail>>();

            (bool, string, Dictionary<int, int>, List<ProductWarehouseAssignment>, List<int>,
                List<RelocationDetail>, Dictionary<int, List<int>>, Dictionary<int, List<RelocationDetail>>,
                WarehouseOptimizationResult) Fail(
                    string status,
                    string msg,
                    List<int>? unallocated = null,
                    Dictionary<int, string>? reasons = null)
            {
                stopwatch.Stop();
                return (
                    false,
                    msg,
                    new Dictionary<int, int>(),
                    new List<ProductWarehouseAssignment>(),
                    unallocated ?? new List<int>(),
                    new List<RelocationDetail>(),
                    emptyTruckWarehouses,
                    emptyTruckRelocations,
                    new WarehouseOptimizationResult
                    {
                        Success = false,
                        IsOptimal = false,
                        Status = status,
                        Message = msg,
                        UnallocatedCount = unallocated?.Count ?? 0,
                        UnallocatedProductReasons = reasons ?? new Dictionary<int, string>(),
                        ExecutionMilliseconds = stopwatch.ElapsedMilliseconds
                    }
                );
            }

            if (optimizationResult == null || !optimizationResult.Success)
                return Fail("InvalidInput", "Container optimization was unsuccessful.");

            if (optimizationResult.Trucks == null || optimizationResult.Trucks.Count == 0)
                return Fail("InvalidInput", "Container optimizer returned no truck data.");

            if (warehouses == null || warehouses.Count == 0)
                return Fail("InvalidInput", "No selected warehouses were provided.");

            if (companyAllocations == null || inventory == null || allProducts == null)
                return Fail("InvalidInput", "Required warehouse allocation data is missing.");

            if (maxStatesPerLayer < 1)
                return Fail("InvalidOptions", "MaxStatesPerLayer must be greater than zero.");

            if (warehouses.Any(x => x.MaxWeight < 0 || x.MaxVolume < 0))
                return Fail("InvalidInput", "Warehouse capacity cannot be negative.");

            if (warehouses.Select(x => x.WarehouseID).Distinct().Count() != warehouses.Count)
                return Fail("InvalidInput", "Duplicate WarehouseID found.");

            if (allProducts.Select(x => x.ProductID).Distinct().Count() != allProducts.Count)
                return Fail("InvalidInput", "Duplicate ProductID found in Products data.");

            relocationWarehouses ??= warehouses;
            if (relocationWarehouses.Select(x => x.WarehouseID).Distinct().Count() != relocationWarehouses.Count)
                return Fail("InvalidInput", "Duplicate WarehouseID found in relocation warehouse data.");

            var warehouseMap = warehouses.ToDictionary(x => x.WarehouseID);
            var relocationWarehouseMap = relocationWarehouses.ToDictionary(x => x.WarehouseID);
            var productMap = allProducts.ToDictionary(x => x.ProductID);

            if (allProducts.Any(product => product.ProductID <= 0 || product.CompanyID <= 0 || product.Weight < 0 || product.Volume < 0))
                return Fail("InvalidProduct", "Product master IDs, companies and dimensions must be valid and dimensions cannot be negative.");
            if (inventory.Any(x => x.Quantity < 0))
                return Fail("InvalidInventory", "Warehouse inventory quantities cannot be negative.");
            var unknownInventoryProducts = inventory
                .Where(x => x.Quantity > 0 && !productMap.ContainsKey(x.ProductID))
                .Select(x => x.ProductID)
                .Distinct()
                .OrderBy(x => x)
                .ToList();
            if (unknownInventoryProducts.Count > 0)
                return Fail("MissingProduct", $"Inventory references products missing from Products master: {string.Join(", ", unknownInventoryProducts)}.");
            if (inventory.Any(x => x.Quantity > 0 && productMap[x.ProductID].CompanyID != x.CompanyID))
                return Fail("InvalidInventory", "Warehouse inventory company does not match the product master company.");

            companyAllocations = companyAllocations
                .Where(x => relocationWarehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            inventory = inventory
                .Where(x => relocationWarehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            if (companyAllocations.Any(x => x.WeightAllocation < 0 || x.VolumeAllocation < 0))
                return Fail("InvalidInput", "Company allocation capacity cannot be negative.");

            if (companyAllocations.Select(x => (x.WarehouseID, x.CompanyID)).Distinct().Count()
                != companyAllocations.Count)
            {
                return Fail("InvalidInput", "Duplicate warehouse and company allocation found.");
            }

            var allocationMap = companyAllocations.ToDictionary(x => (x.WarehouseID, x.CompanyID));

            foreach (var warehouse in relocationWarehouses)
            {
                long allocatedWeight = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.WeightAllocation);

                long allocatedVolume = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.VolumeAllocation);

                if (allocatedWeight > warehouse.MaxWeight || allocatedVolume > warehouse.MaxVolume)
                {
                    return Fail("CapacityExceeded", $"Company allocations exceed Warehouse {warehouse.WarehouseID}'s total capacity.");
                }
            }

            var workingInventory = inventory.Select(x => new WarehouseInventory
            {
                WarehouseID = x.WarehouseID,
                ProductID = x.ProductID,
                CompanyID = x.CompanyID,
                Quantity = x.Quantity
            }).ToList();

            var truckRemaining = optimizationResult.Trucks.ToDictionary(
                t => t.TruckID,
                t => (
                    Weight: (long)Math.Max(0, t.MaxWeight - t.UsedWeight),
                    Volume: (long)Math.Max(0, t.MaxVolume - t.UsedVolume)
                )
            );

            var incomingList = new List<(
                int ProductID,
                string ProductName,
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
                        return Fail("MissingProduct", $"Product {p.ProductID} was not found in Products data.");

                    if (masterProd.Weight < 0 || masterProd.Volume < 0)
                        return Fail("InvalidProduct", $"Invalid dimensions for Product {p.ProductID}.");

                    incomingList.Add((
                        masterProd.ProductID,
                        string.IsNullOrWhiteSpace(masterProd.ProductName) ? p.ProductName : masterProd.ProductName,
                        masterProd.CompanyID,
                        masterProd.Weight,
                        masterProd.Volume,
                        truck.TruckID,
                        p.IsMandatory,
                        p.Value > 0 ? p.Value : masterProd.Value
                    ));
                }
            }

            // Sort mandatory incoming products first so relocation & DP prioritize mandatory cargo
            incomingList = incomingList
                .OrderByDescending(x => x.IsMandatory)
                .ThenBy(x => x.ProductID)
                .ToList();

            (Dictionary<int, (long W, long V)> whUsage, Dictionary<(int WId, int CId), (long W, long V)> compUsage)
                ComputeUsage(List<WarehouseInventory> inv)
            {
                var wU = warehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
                var cU = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));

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

            (Dictionary<int, (long W, long V)> whUsage, Dictionary<(int WId, int CId), (long W, long V)> compUsage)
                ComputeRelocationUsage(List<WarehouseInventory> inv)
            {
                var wU = relocationWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
                var cU = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));

                foreach (var item in inv)
                {
                    if (item.Quantity <= 0 || !productMap.TryGetValue(item.ProductID, out var prod)) continue;
                    long wt = (long)prod.Weight * item.Quantity;
                    long vol = (long)prod.Volume * item.Quantity;
                    wU[item.WarehouseID] = (wU[item.WarehouseID].W + wt, wU[item.WarehouseID].V + vol);

                    var key = (item.WarehouseID, prod.CompanyID);
                    if (cU.ContainsKey(key))
                        cU[key] = (cU[key].W + wt, cU[key].V + vol);
                }
                return (wU, cU);
            }

            var (beforeWhUsage, _) = ComputeUsage(workingInventory);

            int wCount = warehouses.Count;

            // Track cumulative reservations from earlier incoming products during relocation planning
            var reservedWh = relocationWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
            var reservedComp = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));

            var relocations = new List<RelocationDetail>();

            foreach (var inc in incomingList)
            {
                var (wU, cU) = ComputeUsage(workingInventory);

                // 1) Check if incoming fits strictly under company allocation (including prior reservations)
                var strictFitWh = warehouses
                    .Where(w =>
                    {
                        var key = (w.WarehouseID, inc.CompanyID);
                        if (!allocationMap.TryGetValue(key, out var alloc)) return false;
                        var curC = cU[key];
                        var resC = reservedComp[key];
                        var curW = wU[w.WarehouseID];
                        var resW = reservedWh[w.WarehouseID];
                        return curC.W + resC.W + inc.Weight <= alloc.WeightAllocation &&
                               curC.V + resC.V + inc.Volume <= alloc.VolumeAllocation &&
                               curW.W + resW.W + inc.Weight <= w.MaxWeight &&
                               curW.V + resW.V + inc.Volume <= w.MaxVolume;
                    })
                    .OrderByDescending(w => (w.MaxWeight - wU[w.WarehouseID].W - reservedWh[w.WarehouseID].W) +
                                           (w.MaxVolume - wU[w.WarehouseID].V - reservedWh[w.WarehouseID].V))
                    .FirstOrDefault();

                if (strictFitWh != null)
                {
                    var key = (strictFitWh.WarehouseID, inc.CompanyID);
                    reservedWh[strictFitWh.WarehouseID] = (reservedWh[strictFitWh.WarehouseID].W + inc.Weight, reservedWh[strictFitWh.WarehouseID].V + inc.Volume);
                    reservedComp[key] = (reservedComp[key].W + inc.Weight, reservedComp[key].V + inc.Volume);
                    continue;
                }

                // 2) Try relocating existing inventory of this company to free space in a selected warehouse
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

                        var (curDestW, curDestC) = ComputeRelocationUsage(workingInventory);

                        var possibleDestinations = relocationWarehouses
                            .Where(dest => dest.WarehouseID != sourceWh.WarehouseID)
                            .Select(dest =>
                            {
                                var destKey = (dest.WarehouseID, inc.CompanyID);
                                if (!allocationMap.TryGetValue(destKey, out var destAlloc))
                                    return (Warehouse: dest, Fits: false, Headroom: -1L);

                                var dW = curDestW[dest.WarehouseID];
                                var rW = reservedWh[dest.WarehouseID];
                                var dC = curDestC[destKey];
                                var rC = reservedComp[destKey];
                                bool fits = dC.W + rC.W + prod.Weight <= destAlloc.WeightAllocation &&
                                            dC.V + rC.V + prod.Volume <= destAlloc.VolumeAllocation &&
                                            dW.W + rW.W + prod.Weight <= dest.MaxWeight &&
                                            dW.V + rW.V + prod.Volume <= dest.MaxVolume;

                                long headroom = Math.Min(
                                    destAlloc.WeightAllocation - dC.W - rC.W,
                                    dest.MaxWeight - dW.W - rW.W
                                ) + Math.Min(
                                    destAlloc.VolumeAllocation - dC.V - rC.V,
                                    dest.MaxVolume - dW.V - rW.V
                                );

                                return (Warehouse: dest, Fits: fits, Headroom: headroom);
                            })
                            .Where(x => x.Fits &&
                                shortestDistances != null &&
                                shortestDistances.TryGetValue($"{sourceWh.WarehouseID}->{x.Warehouse.WarehouseID}", out double distance) &&
                                double.IsFinite(distance) &&
                                optimizationResult.Trucks.Any(truck =>
                                    truckRemaining.TryGetValue(truck.TruckID, out var remaining) &&
                                    remaining.Weight >= prod.Weight &&
                                    remaining.Volume >= prod.Volume))
                            .OrderBy(x => shortestDistances![$"{sourceWh.WarehouseID}->{x.Warehouse.WarehouseID}"])
                            .ThenByDescending(x => x.Headroom)
                            .ThenBy(x => x.Warehouse.WarehouseID)
                            .ToList();

                        if (possibleDestinations.Count == 0) continue;

                        var possibleIds = possibleDestinations.Select(x => x.Warehouse.WarehouseID).ToList();

                        long needW = Math.Max(0, (cU[sourceKey].W + reservedComp[sourceKey].W + inc.Weight) - sourceAlloc.WeightAllocation);
                        long needV = Math.Max(0, (cU[sourceKey].V + reservedComp[sourceKey].V + inc.Volume) - sourceAlloc.VolumeAllocation);
                        long whNeedW = Math.Max(0, (wU[sourceWh.WarehouseID].W + reservedWh[sourceWh.WarehouseID].W + inc.Weight) - sourceWh.MaxWeight);
                        long whNeedV = Math.Max(0, (wU[sourceWh.WarehouseID].V + reservedWh[sourceWh.WarehouseID].V + inc.Volume) - sourceWh.MaxVolume);

                        long reqQty = 1;
                        if (prod.Weight > 0) reqQty = Math.Max(reqQty, (Math.Max(needW, whNeedW) + prod.Weight - 1) / prod.Weight);
                        if (prod.Volume > 0) reqQty = Math.Max(reqQty, (Math.Max(needV, whNeedV) + prod.Volume - 1) / prod.Volume);
                        reqQty = Math.Min(reqQty, item.Quantity);

                        var chosen = possibleDestinations.FirstOrDefault(destination =>
                        {
                            var destinationKey = (destination.Warehouse.WarehouseID, inc.CompanyID);
                            var destinationAllocation = allocationMap[destinationKey];
                            var destinationWarehouseUsage = curDestW[destination.Warehouse.WarehouseID];
                            var destinationCompanyUsage = curDestC[destinationKey];
                            var destinationWarehouseReservation = reservedWh[destination.Warehouse.WarehouseID];
                            var destinationCompanyReservation = reservedComp[destinationKey];

                            long weightCapacity = Math.Min(
                                destinationAllocation.WeightAllocation - destinationCompanyUsage.W - destinationCompanyReservation.W,
                                destination.Warehouse.MaxWeight - destinationWarehouseUsage.W - destinationWarehouseReservation.W);
                            long volumeCapacity = Math.Min(
                                destinationAllocation.VolumeAllocation - destinationCompanyUsage.V - destinationCompanyReservation.V,
                                destination.Warehouse.MaxVolume - destinationWarehouseUsage.V - destinationWarehouseReservation.V);
                            long maxQuantityByWeight = prod.Weight > 0 ? weightCapacity / prod.Weight : reqQty;
                            long maxQuantityByVolume = prod.Volume > 0 ? volumeCapacity / prod.Volume : reqQty;
                            long quantity = Math.Min(reqQty, Math.Min(maxQuantityByWeight, maxQuantityByVolume));
                            return quantity > 0 && optimizationResult.Trucks.Any(truck =>
                                truckRemaining.TryGetValue(truck.TruckID, out var remaining) &&
                                remaining.Weight >= (long)prod.Weight * quantity &&
                                remaining.Volume >= (long)prod.Volume * quantity);
                        });
                        if (chosen.Warehouse == null) continue;

                        var destKeyChosen = (chosen.Warehouse.WarehouseID, inc.CompanyID);
                        var destAllocChosen = allocationMap[destKeyChosen];
                        var destWUsed = curDestW[chosen.Warehouse.WarehouseID];
                        var destWRes = reservedWh[chosen.Warehouse.WarehouseID];
                        var destCUsed = curDestC[destKeyChosen];
                        var destCRes = reservedComp[destKeyChosen];

                        long maxByDestW = prod.Weight > 0
                            ? Math.Min(destAllocChosen.WeightAllocation - destCUsed.W - destCRes.W, chosen.Warehouse.MaxWeight - destWUsed.W - destWRes.W) / prod.Weight
                            : reqQty;
                        long maxByDestV = prod.Volume > 0
                            ? Math.Min(destAllocChosen.VolumeAllocation - destCUsed.V - destCRes.V, chosen.Warehouse.MaxVolume - destWUsed.V - destWRes.V) / prod.Volume
                            : reqQty;

                        int qtyToMove = (int)Math.Min(reqQty, Math.Min(maxByDestW, maxByDestV));
                        if (qtyToMove <= 0) continue;

                        long moveWeight = (long)prod.Weight * qtyToMove;
                        long moveVolume = (long)prod.Volume * qtyToMove;

                        var assignedTruck = optimizationResult.Trucks
                            .OrderBy(t => t.TruckID)
                            .FirstOrDefault(t =>
                                truckRemaining.TryGetValue(t.TruckID, out var rem) &&
                                rem.Weight >= moveWeight &&
                                rem.Volume >= moveVolume);

                        if (assignedTruck == null) continue;

                        var remCap = truckRemaining[assignedTruck.TruckID];
                        truckRemaining[assignedTruck.TruckID] = (remCap.Weight - moveWeight, remCap.Volume - moveVolume);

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
                            SourceWarehouseName = sourceWh.WarehouseName,
                            DestinationWarehouseID = chosen.Warehouse.WarehouseID,
                            DestinationWarehouseName = chosen.Warehouse.WarehouseName,
                            PossibleDestinationWarehouseIDs = possibleIds,
                            TruckID = assignedTruck.TruckID,
                            ShortestPathCost = 0,
                            PathWarehouseIDs = new List<int> { sourceWh.WarehouseID, chosen.Warehouse.WarehouseID }
                        });

                        var updatedUsage = ComputeUsage(workingInventory);
                        wU = updatedUsage.whUsage;
                        cU = updatedUsage.compUsage;

                        if (cU[sourceKey].W + reservedComp[sourceKey].W + inc.Weight <= sourceAlloc.WeightAllocation &&
                            cU[sourceKey].V + reservedComp[sourceKey].V + inc.Volume <= sourceAlloc.VolumeAllocation &&
                            wU[sourceWh.WarehouseID].W + reservedWh[sourceWh.WarehouseID].W + inc.Weight <= sourceWh.MaxWeight &&
                            wU[sourceWh.WarehouseID].V + reservedWh[sourceWh.WarehouseID].V + inc.Volume <= sourceWh.MaxVolume)
                        {
                            reservedWh[sourceWh.WarehouseID] = (reservedWh[sourceWh.WarehouseID].W + inc.Weight, reservedWh[sourceWh.WarehouseID].V + inc.Volume);
                            reservedComp[sourceKey] = (reservedComp[sourceKey].W + inc.Weight, reservedComp[sourceKey].V + inc.Volume);
                            freedSpace = true;
                            break;
                        }
                    }

                    if (freedSpace) break;
                }

                // 3) If strict company quota wasn't available in the selected warehouses, reserve physical warehouse capacity
                if (!freedSpace)
                {
                    continue;
                }
            }

            // Bottom-Up Sparse Multi-Dimensional DP over incoming products
            // Strictly enforces physical warehouse limits (MaxWeight, MaxVolume) and strongly prioritizes dedicated Company Quotas!
            var wIndexMap = new Dictionary<int, int>();
            for (int i = 0; i < warehouses.Count; i++) wIndexMap[warehouses[i].WarehouseID] = i;

            var cIndexMap = new Dictionary<(int, int), int>();
            for (int i = 0; i < companyAllocations.Count; i++)
                cIndexMap[(companyAllocations[i].WarehouseID, companyAllocations[i].CompanyID)] = i;

            var (initWMap, initCMap) = ComputeUsage(workingInventory);
            var overCapacityWarehouse = warehouses.FirstOrDefault(warehouse =>
                initWMap[warehouse.WarehouseID].W > warehouse.MaxWeight ||
                initWMap[warehouse.WarehouseID].V > warehouse.MaxVolume);
            if (overCapacityWarehouse != null)
            {
                return Fail(
                    "ExistingInventoryExceedsCapacity",
                    $"Existing inventory at warehouse {overCapacityWarehouse.WarehouseID} exceeds its physical weight or volume capacity after legal relocation planning.");
            }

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
                StrictQuotaCount = 0,
                TotalWeight = initTotalW,
                TotalVolume = initTotalV
            };

            var currentLayer = new Dictionary<string, DPState>
            {
                [CreateStateKey(initialState)] = initialState
            };
            long totalWhWeightCap = warehouses.Sum(x => (long)x.MaxWeight);
            long totalWhVolumeCap = warehouses.Sum(x => (long)x.MaxVolume);

            long generatedTransitions = 0;
            int maxStatesInLayer = 1;
            int processedProducts = 0;
            bool wasPruned = false;

            for (int idx = 0; idx < incomingList.Count; idx++)
            {
                var prod = incomingList[idx];
                var nextLayer = new Dictionary<string, DPState>();

                foreach (var state in currentLayer.Values)
                {
                    if (!prod.IsMandatory)
                    {
                        var skipState = CreateNextState(state, -1, prod.Weight, prod.Volume, false, false);
                        AddState(nextLayer, skipState);
                        generatedTransitions++;
                    }

                    foreach (var wh in warehouses)
                    {
                        int wIdx = wIndexMap[wh.WarehouseID];
                        long newWW = state.WarehouseUsage[wIdx * 2] + prod.Weight;
                        long newWV = state.WarehouseUsage[wIdx * 2 + 1] + prod.Volume;
                        var compKey = (wh.WarehouseID, prod.CompanyID);

                        if (newWW > wh.MaxWeight || newWV > wh.MaxVolume ||
                            !cIndexMap.TryGetValue(compKey, out int cIdx))
                        {
                            continue;
                        }

                        var alloc = allocationMap[compKey];
                        long newCW = state.CompanyUsage[cIdx * 2] + prod.Weight;
                        long newCV = state.CompanyUsage[cIdx * 2 + 1] + prod.Volume;
                        if (newCW > alloc.WeightAllocation || newCV > alloc.VolumeAllocation)
                            continue;

                        var allocState = CreateNextState(state, wh.WarehouseID, prod.Weight, prod.Volume, true, true);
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
                    string reason = warehouses.Any(w => allocationMap.ContainsKey((w.WarehouseID, prod.CompanyID)))
                        ? "Company allocation or remaining warehouse capacity is insufficient; legal relocation may be blocked by remaining truck capacity."
                        : $"No WarehouseCompanyAllocation exists for company {prod.CompanyID} in the selected warehouses.";
                    return Fail(
                        "NoFeasibleAllocation",
                        $"Product {prod.ProductName} (#{prod.ProductID}) cannot be allocated. {reason}",
                        new List<int> { prod.ProductID },
                        new Dictionary<int, string> { [prod.ProductID] = reason }
                    );
                }

                maxStatesInLayer = Math.Max(maxStatesInLayer, nextLayer.Count);
                long whBeam = warehouses.Count >= 4 ? 12000L : 30000L;
                long stateLimit = Math.Min(maxStatesPerLayer, whBeam);
                if (nextLayer.Count > stateLimit)
                {
                    wasPruned = true;
                    currentLayer = nextLayer.Values
                        .OrderByDescending(s => s.AllocatedCount)
                        .ThenByDescending(s => StateBalancedUtilization(s, totalWhWeightCap, totalWhVolumeCap))
                        .ThenByDescending(s => StateCombinedUtilization(s, totalWhWeightCap, totalWhVolumeCap))
                        .ThenBy(s => string.Join(",", s.Assignments))
                        .Take((int)stateLimit)
                        .ToDictionary(CreateStateKey);
                }
                else
                {
                    currentLayer = nextLayer;
                }

                processedProducts++;
            }

            DPState? bestState = null;
            foreach (var st in currentLayer.Values)
            {
                if (bestState == null || IsBetterState(st, bestState, totalWhWeightCap, totalWhVolumeCap))
                    bestState = st;
            }

            if (bestState == null)
                return Fail("NoSolution", "No valid warehouse allocation was found.");

            var productWarehouseMap = new Dictionary<int, int>();
            var warehouseAllocations = new List<ProductWarehouseAssignment>();
            var unallocatedIds = new List<int>();
            var truckWarehouses = optimizationResult.Trucks.ToDictionary(t => t.TruckID, _ => new List<int>());

            for (int i = 0; i < incomingList.Count; i++)
            {
                var inc = incomingList[i];
                int whId = bestState.Assignments[i];

                if (whId == -1)
                {
                    if (inc.IsMandatory)
                        return Fail("MandatoryAllocationImpossible", $"Mandatory product {inc.ProductID} could not be allocated.");
                    unallocatedIds.Add(inc.ProductID);
                }
                else
                {
                    productWarehouseMap[inc.ProductID] = whId;
                    var wh = warehouseMap[whId];
                    warehouseAllocations.Add(new ProductWarehouseAssignment
                    {
                        ProductID = inc.ProductID,
                        ProductName = inc.ProductName,
                        CompanyID = inc.CompanyID,
                        WarehouseID = wh.WarehouseID,
                        WarehouseName = wh.WarehouseName,
                        TruckID = inc.TruckID,
                        Weight = inc.Weight,
                        Volume = inc.Volume,
                        Value = inc.Value,
                        IsMandatory = inc.IsMandatory
                    });

                    if (!truckWarehouses[inc.TruckID].Contains(whId))
                        truckWarehouses[inc.TruckID].Add(whId);
                }
            }

            if (unallocatedIds.Count > 0)
            {
                var reasons = new Dictionary<int, string>();
                foreach (int productId in unallocatedIds)
                {
                    var product = incomingList.First(x => x.ProductID == productId);
                    bool hasQuota = warehouses.Any(w => allocationMap.ContainsKey((w.WarehouseID, product.CompanyID)));
                    reasons[productId] = hasQuota
                        ? "Company quota or remaining warehouse capacity is insufficient; legal inventory relocation may also be limited by truck capacity."
                        : $"No WarehouseCompanyAllocation exists for company {product.CompanyID} in the selected warehouses.";
                }

                string message = $"Warehouse allocation is impossible for {unallocatedIds.Count} selected product(s); partial allocation was discarded. " +
                    string.Join(" ", reasons.Select(x => $"Product {x.Key}: {x.Value}"));
                return Fail("NoFeasibleAllocation", message, unallocatedIds, reasons);
            }

            foreach (var truck in optimizationResult.Trucks)
            {
                long relocatedWeight = relocations
                    .Where(relocation => relocation.TruckID == truck.TruckID)
                    .Sum(relocation => (long)relocation.Weight * relocation.Quantity);
                long relocatedVolume = relocations
                    .Where(relocation => relocation.TruckID == truck.TruckID)
                    .Sum(relocation => (long)relocation.Volume * relocation.Quantity);
                truck.RemainingWeight = (int)Math.Max(0, (long)truck.MaxWeight - truck.UsedWeight - relocatedWeight);
                truck.RemainingVolume = (int)Math.Max(0, (long)truck.MaxVolume - truck.UsedVolume - relocatedVolume);
            }

            var truckRelocations = relocations
                .GroupBy(r => r.TruckID)
                .ToDictionary(g => g.Key, g => g.ToList());

            var warehouseCapacities = new List<WarehouseCapacityBreakdown>();
            for (int i = 0; i < warehouses.Count; i++)
            {
                var wh = warehouses[i];
                var before = beforeWhUsage[wh.WarehouseID];
                long afterW = bestState.WarehouseUsage[i * 2];
                long afterV = bestState.WarehouseUsage[i * 2 + 1];

                decimal wUtilWh = wh.MaxWeight == 0 ? 0 : Math.Round((decimal)afterW / wh.MaxWeight * 100, 2);
                decimal vUtilWh = wh.MaxVolume == 0 ? 0 : Math.Round((decimal)afterV / wh.MaxVolume * 100, 2);

                warehouseCapacities.Add(new WarehouseCapacityBreakdown
                {
                    WarehouseID = wh.WarehouseID,
                    WarehouseName = wh.WarehouseName,
                    MaxWeight = wh.MaxWeight,
                    MaxVolume = wh.MaxVolume,
                    BeforeWeight = before.W,
                    BeforeVolume = before.V,
                    AfterWeight = afterW,
                    AfterVolume = afterV,
                    RemainingWeight = Math.Max(0, wh.MaxWeight - afterW),
                    RemainingVolume = Math.Max(0, wh.MaxVolume - afterV),
                    WeightUtilizationPercent = wUtilWh,
                    VolumeUtilizationPercent = vUtilWh,
                    IncomingAssignedCount = warehouseAllocations.Count(a => a.WarehouseID == wh.WarehouseID),
                    RelocatedOutCount = relocations.Count(r => r.SourceWarehouseID == wh.WarehouseID),
                    RelocatedInCount = relocations.Count(r => r.DestinationWarehouseID == wh.WarehouseID)
                });
            }

            decimal weightUtil = totalWhWeightCap == 0 ? 0 : Math.Round((decimal)bestState.TotalWeight / totalWhWeightCap * 100, 2);
            decimal volumeUtil = totalWhVolumeCap == 0 ? 0 : Math.Round((decimal)bestState.TotalVolume / totalWhVolumeCap * 100, 2);
            decimal balancedUtil = Math.Round(Math.Min(weightUtil, volumeUtil), 2);

            string status = wasPruned ? "NearOptimal" : "Optimal";
            string msg = wasPruned
                ? $"All {productWarehouseMap.Count} incoming products were allocated within capacity after bounded state pruning."
                : $"All {productWarehouseMap.Count} incoming products allocated within company and warehouse capacity limits.";

            stopwatch.Stop();

            var analysis = new WarehouseOptimizationResult
            {
                Success = true,
                IsOptimal = !wasPruned && unallocatedIds.Count == 0,
                Status = status,
                Message = msg,
                ExecutionMilliseconds = stopwatch.ElapsedMilliseconds,
                ProcessedProducts = processedProducts,
                TotalIncomingProducts = incomingList.Count,
                TotalWarehouses = warehouses.Count,
                TotalCompanies = incomingList.Select(x => x.CompanyID).Distinct().Count(),
                AllocatedCount = productWarehouseMap.Count,
                UnallocatedCount = unallocatedIds.Count,
                RelocationCount = relocations.Count,
                GeneratedTransitions = generatedTransitions,
                MaxStatesInLayer = maxStatesInLayer,
                FinalStateCount = currentLayer.Count,
                WeightUtilizationPercent = weightUtil,
                VolumeUtilizationPercent = volumeUtil,
                BalancedUtilizationPercent = balancedUtil,
                ProblemClassification = "Sparse multi-dimensional dynamic programming",
                GrowthCategory = "State-dependent; beam-bounded when pruning is needed",
                GrowthFormula = $"{generatedTransitions:N0} generated DP transitions; peak layer {maxStatesInLayer:N0} states.",
                GrowthRate = "O(P × S_max × W) for the DP; relocation planning scans existing inventory.",
                TimeComplexity = "O(P × S_max × W) for the DP, plus inventory relocation scans.",
                SpaceComplexity = "O(S_max × (W + C + P))",
                Log10PossibleAssignments = 0,
                ApproximatePossibleAssignments = "Not enumerated; DP state and transition counts are reported.",
                WarehouseCapacities = warehouseCapacities
            };

            return (
                true,
                msg,
                productWarehouseMap,
                warehouseAllocations,
                unallocatedIds,
                relocations,
                truckWarehouses,
                truckRelocations,
                analysis
            );
        }

        private static DPState CreateNextState(DPState previous, int warehouseID, int weight, int volume, bool allocated, bool strictQuota)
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
                StrictQuotaCount = previous.StrictQuotaCount + (strictQuota ? 1 : 0),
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
            if (state.AllocatedCount > existing.AllocatedCount ||
                (state.AllocatedCount == existing.AllocatedCount && CompareAssignments(state.Assignments, existing.Assignments) < 0))
            {
                layer[key] = state;
            }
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

            decimal cCombined = cW + cV;
            decimal pCombined = pW + pV;
            if (cCombined != pCombined) return cCombined > pCombined;
            return CompareAssignments(candidate.Assignments, current.Assignments) < 0;
        }

        private static decimal StateBalancedUtilization(DPState state, long totalWCap, long totalVCap)
        {
            decimal w = totalWCap == 0 ? 0 : (decimal)state.TotalWeight / totalWCap;
            decimal v = totalVCap == 0 ? 0 : (decimal)state.TotalVolume / totalVCap;
            return Math.Min(w, v);
        }

        private static decimal StateCombinedUtilization(DPState state, long totalWCap, long totalVCap)
        {
            decimal w = totalWCap == 0 ? 0 : (decimal)state.TotalWeight / totalWCap;
            decimal v = totalVCap == 0 ? 0 : (decimal)state.TotalVolume / totalVCap;
            return w + v;
        }

        private static int CompareAssignments(int[] left, int[] right)
        {
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                int compare = left[i].CompareTo(right[i]);
                if (compare != 0) return compare;
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}
