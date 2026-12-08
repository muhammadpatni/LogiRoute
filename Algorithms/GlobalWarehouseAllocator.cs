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
            public int SelectedWarehouseCount { get; set; }
            public double FallbackDistance { get; set; }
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
            if (relocationWarehouses.Any(x => x.MaxWeight < 0 || x.MaxVolume < 0))
                return Fail("InvalidInput", "Relocation warehouse capacity cannot be negative.");
            if (relocationWarehouses.Select(x => x.WarehouseID).Distinct().Count() != relocationWarehouses.Count)
                return Fail("InvalidInput", "Duplicate WarehouseID found in relocation warehouse data.");

            var selectedWarehouseIds = warehouses.Select(x => x.WarehouseID).ToHashSet();
            var allCandidateWarehouses = warehouses
                .Concat(relocationWarehouses.Where(w => !selectedWarehouseIds.Contains(w.WarehouseID)))
                .ToList();

            var warehouseMap = warehouses.ToDictionary(x => x.WarehouseID);
            var relocationWarehouseMap = relocationWarehouses.ToDictionary(x => x.WarehouseID);
            var allCandidateWarehouseMap = allCandidateWarehouses.ToDictionary(x => x.WarehouseID);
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
                .Where(x => allCandidateWarehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            inventory = inventory
                .Where(x => allCandidateWarehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            if (companyAllocations.Any(x => x.WeightAllocation < 0 || x.VolumeAllocation < 0))
                return Fail("InvalidInput", "Company allocation capacity cannot be negative.");

            if (companyAllocations.Select(x => (x.WarehouseID, x.CompanyID)).Distinct().Count()
                != companyAllocations.Count)
            {
                return Fail("InvalidInput", "Duplicate warehouse and company allocation found.");
            }

            var allocationMap = companyAllocations.ToDictionary(x => (x.WarehouseID, x.CompanyID));

            foreach (var warehouse in allCandidateWarehouses)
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
                ComputeAllUsage(List<WarehouseInventory> inv)
            {
                var wU = allCandidateWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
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

            double GetMinDistanceFromSelected(int targetWhId)
            {
                if (selectedWarehouseIds.Contains(targetWhId) || shortestDistances == null)
                    return 0;

                double best = double.PositiveInfinity;
                foreach (var sw in warehouses)
                {
                    if (shortestDistances.TryGetValue($"{sw.WarehouseID}->{targetWhId}", out double forward) && double.IsFinite(forward))
                        best = Math.Min(best, forward);
                    if (shortestDistances.TryGetValue($"{targetWhId}->{sw.WarehouseID}", out double reverse) && double.IsFinite(reverse))
                        best = Math.Min(best, reverse);
                }
                return best;
            }

            var (beforeWhUsage, _) = ComputeAllUsage(workingInventory);

            // Track cumulative reservations from earlier incoming products during relocation planning
            var reservedWh = allCandidateWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
            var reservedComp = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));

            var relocations = new List<RelocationDetail>();
            var companiesNeedingFallback = new HashSet<int>();

            Warehouse? TryReserveOrRelocate(
                (int ProductID, string ProductName, int CompanyID, int Weight, int Volume, int TruckID, bool IsMandatory, decimal Value) inc,
                List<Warehouse> candidateSources,
                bool orderByDistanceFromSelected)
            {
                var (wU, cU) = ComputeAllUsage(workingInventory);

                var directCandidates = candidateSources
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
                    });

                var strictFitWh = (orderByDistanceFromSelected
                    ? directCandidates
                        .OrderBy(w => GetMinDistanceFromSelected(w.WarehouseID))
                        .ThenByDescending(w => (w.MaxWeight - wU[w.WarehouseID].W - reservedWh[w.WarehouseID].W) +
                                               (w.MaxVolume - wU[w.WarehouseID].V - reservedWh[w.WarehouseID].V))
                        .ThenBy(w => w.WarehouseID)
                    : directCandidates
                        .OrderByDescending(w => (w.MaxWeight - wU[w.WarehouseID].W - reservedWh[w.WarehouseID].W) +
                                                (w.MaxVolume - wU[w.WarehouseID].V - reservedWh[w.WarehouseID].V))
                        .ThenBy(w => w.WarehouseID))
                    .FirstOrDefault();

                if (strictFitWh != null)
                {
                    var key = (strictFitWh.WarehouseID, inc.CompanyID);
                    reservedWh[strictFitWh.WarehouseID] = (reservedWh[strictFitWh.WarehouseID].W + inc.Weight, reservedWh[strictFitWh.WarehouseID].V + inc.Volume);
                    reservedComp[key] = (reservedComp[key].W + inc.Weight, reservedComp[key].V + inc.Volume);
                    return strictFitWh;
                }

                var relocSources = candidateSources
                    .Where(w => allocationMap.ContainsKey((w.WarehouseID, inc.CompanyID)))
                    .OrderBy(w => orderByDistanceFromSelected ? GetMinDistanceFromSelected(w.WarehouseID) : 0)
                    .ThenBy(w => w.WarehouseID)
                    .ToList();

                Warehouse? bestSourceWh = null;
                List<WarehouseInventory>? bestInv = null;
                Dictionary<int, (long Weight, long Volume)>? bestTrucks = null;
                List<RelocationDetail>? bestAddedRelocs = null;
                double bestRelocCost = double.PositiveInfinity;

                var masterInvSnapshot = workingInventory.Select(x => new WarehouseInventory
                {
                    WarehouseID = x.WarehouseID,
                    ProductID = x.ProductID,
                    CompanyID = x.CompanyID,
                    Quantity = x.Quantity
                }).ToList();
                var masterTruckSnapshot = new Dictionary<int, (long Weight, long Volume)>(truckRemaining);
                int masterRelocCount = relocations.Count;

                foreach (var sourceWh in relocSources)
                {
                    workingInventory = masterInvSnapshot.Select(x => new WarehouseInventory
                    {
                        WarehouseID = x.WarehouseID,
                        ProductID = x.ProductID,
                        CompanyID = x.CompanyID,
                        Quantity = x.Quantity
                    }).ToList();
                    truckRemaining = new Dictionary<int, (long Weight, long Volume)>(masterTruckSnapshot);
                    if (relocations.Count > masterRelocCount)
                        relocations.RemoveRange(masterRelocCount, relocations.Count - masterRelocCount);
                    var resetUsage = ComputeAllUsage(workingInventory);
                    wU = resetUsage.whUsage;
                    cU = resetUsage.compUsage;

                    var sourceKey = (sourceWh.WarehouseID, inc.CompanyID);
                    var sourceAlloc = allocationMap[sourceKey];

                    long initNeedW = Math.Max(0, (cU[sourceKey].W + reservedComp[sourceKey].W + inc.Weight) - sourceAlloc.WeightAllocation);
                    long initNeedV = Math.Max(0, (cU[sourceKey].V + reservedComp[sourceKey].V + inc.Volume) - sourceAlloc.VolumeAllocation);
                    long initWhNeedW = Math.Max(0, (wU[sourceWh.WarehouseID].W + reservedWh[sourceWh.WarehouseID].W + inc.Weight) - sourceWh.MaxWeight);
                    long initWhNeedV = Math.Max(0, (wU[sourceWh.WarehouseID].V + reservedWh[sourceWh.WarehouseID].V + inc.Volume) - sourceWh.MaxVolume);
                    long deficitW = Math.Max(initNeedW, initWhNeedW);
                    long deficitV = Math.Max(initNeedV, initWhNeedV);
                    bool needSameCompanyOnly = initNeedW > 0 || initNeedV > 0;

                    double MinLegalDestDist(WarehouseInventory invItem)
                    {
                        var p = productMap[invItem.ProductID];
                        if (!optimizationResult.Trucks.Any(t =>
                                truckRemaining.TryGetValue(t.TruckID, out var rem) &&
                                rem.Weight >= p.Weight && rem.Volume >= p.Volume))
                            return double.PositiveInfinity;

                        double minD = double.PositiveInfinity;
                        foreach (var dest in relocationWarehouses)
                        {
                            if (dest.WarehouseID == sourceWh.WarehouseID) continue;
                            var dKey = (dest.WarehouseID, invItem.CompanyID);
                            if (!allocationMap.TryGetValue(dKey, out var dAlloc)) continue;
                            if (shortestDistances == null ||
                                !shortestDistances.TryGetValue($"{sourceWh.WarehouseID}->{dest.WarehouseID}", out double d) ||
                                !double.IsFinite(d)) continue;
                            var dW = wU[dest.WarehouseID];
                            var rW = reservedWh[dest.WarehouseID];
                            var dC = cU[dKey];
                            var rC = reservedComp[dKey];
                            if (dC.W + rC.W + p.Weight <= dAlloc.WeightAllocation &&
                                dC.V + rC.V + p.Volume <= dAlloc.VolumeAllocation &&
                                dW.W + rW.W + p.Weight <= dest.MaxWeight &&
                                dW.V + rW.V + p.Volume <= dest.MaxVolume)
                            {
                                minD = Math.Min(minD, d);
                            }
                        }
                        return minD;
                    }

                    var movableItems = workingInventory
                        .Where(x => x.WarehouseID == sourceWh.WarehouseID &&
                                    x.Quantity > 0 &&
                                    (!needSameCompanyOnly || x.CompanyID == inc.CompanyID))
                        .Select(x => (Item: x, MinDist: MinLegalDestDist(x)))
                        .Where(x => double.IsFinite(x.MinDist))
                        .OrderByDescending(x => x.Item.CompanyID == inc.CompanyID ? 1 : 0)
                        .ThenBy(x => x.MinDist)
                        .ThenByDescending(x =>
                        {
                            var p = productMap[x.Item.ProductID];
                            long coversW = Math.Min((long)p.Weight * x.Item.Quantity, deficitW);
                            long coversV = Math.Min((long)p.Volume * x.Item.Quantity, deficitV);
                            bool clearsSingle = (deficitW == 0 || p.Weight >= deficitW) && (deficitV == 0 || p.Volume >= deficitV);
                            return (clearsSingle ? 1_000_000_000L : 0L) + coversW + coversV * 100L;
                        })
                        .Select(x => x.Item)
                        .ToList();

                    bool sourceSucceeded = false;
                    double sourceRelocCost = 0;

                    foreach (var item in movableItems)
                    {
                        var prod = productMap[item.ProductID];
                        if (prod.Weight <= 0 && prod.Volume <= 0) continue;

                        long curCompNeedW = Math.Max(0, (cU[sourceKey].W + reservedComp[sourceKey].W + inc.Weight) - sourceAlloc.WeightAllocation);
                        long curCompNeedV = Math.Max(0, (cU[sourceKey].V + reservedComp[sourceKey].V + inc.Volume) - sourceAlloc.VolumeAllocation);
                        long curWhNeedW = Math.Max(0, (wU[sourceWh.WarehouseID].W + reservedWh[sourceWh.WarehouseID].W + inc.Weight) - sourceWh.MaxWeight);
                        long curWhNeedV = Math.Max(0, (wU[sourceWh.WarehouseID].V + reservedWh[sourceWh.WarehouseID].V + inc.Volume) - sourceWh.MaxVolume);

                        // Only move another company's item if physical warehouse capacity is still exceeded;
                        // if only company quota is exceeded, moving another company won't free inc's company quota.
                        if (item.CompanyID != inc.CompanyID && curWhNeedW == 0 && curWhNeedV == 0)
                            continue;

                        var (curDestW, curDestC) = ComputeAllUsage(workingInventory);

                        var possibleDestinations = relocationWarehouses
                            .Where(dest => dest.WarehouseID != sourceWh.WarehouseID)
                            .Select(dest =>
                            {
                                var destKey = (dest.WarehouseID, item.CompanyID);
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

                        long needW = item.CompanyID == inc.CompanyID ? curCompNeedW : 0;
                        long needV = item.CompanyID == inc.CompanyID ? curCompNeedV : 0;
                        long whNeedW = curWhNeedW;
                        long whNeedV = curWhNeedV;

                        long reqQty = 1;
                        if (prod.Weight > 0) reqQty = Math.Max(reqQty, (Math.Max(needW, whNeedW) + prod.Weight - 1) / prod.Weight);
                        if (prod.Volume > 0) reqQty = Math.Max(reqQty, (Math.Max(needV, whNeedV) + prod.Volume - 1) / prod.Volume);
                        reqQty = Math.Min(reqQty, item.Quantity);

                        var chosen = possibleDestinations.FirstOrDefault(destination =>
                        {
                            var destinationKey = (destination.Warehouse.WarehouseID, item.CompanyID);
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

                        var destKeyChosen = (chosen.Warehouse.WarehouseID, item.CompanyID);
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

                        // Best-fit container: pick the truck with the tightest remaining capacity that still fits this relocation
                        var assignedTruck = optimizationResult.Trucks
                            .Where(t =>
                                truckRemaining.TryGetValue(t.TruckID, out var rem) &&
                                rem.Weight >= moveWeight &&
                                rem.Volume >= moveVolume)
                            .OrderBy(t => truckRemaining[t.TruckID].Volume - moveVolume)
                            .ThenBy(t => truckRemaining[t.TruckID].Weight - moveWeight)
                            .ThenBy(t => t.TruckID)
                            .FirstOrDefault();

                        if (assignedTruck == null) continue;

                        var remCap = truckRemaining[assignedTruck.TruckID];
                        truckRemaining[assignedTruck.TruckID] = (remCap.Weight - moveWeight, remCap.Volume - moveVolume);

                        item.Quantity -= qtyToMove;
                        var destItem = workingInventory.FirstOrDefault(x =>
                            x.WarehouseID == chosen.Warehouse.WarehouseID &&
                            x.ProductID == item.ProductID &&
                            x.CompanyID == item.CompanyID);

                        if (destItem == null)
                        {
                            workingInventory.Add(new WarehouseInventory
                            {
                                WarehouseID = chosen.Warehouse.WarehouseID,
                                ProductID = item.ProductID,
                                CompanyID = item.CompanyID,
                                Quantity = qtyToMove
                            });
                        }
                        else
                        {
                            destItem.Quantity += qtyToMove;
                        }

                        double legDist = shortestDistances![$"{sourceWh.WarehouseID}->{chosen.Warehouse.WarehouseID}"];
                        sourceRelocCost += legDist;

                        relocations.Add(new RelocationDetail
                        {
                            ProductID = prod.ProductID,
                            ProductName = prod.ProductName,
                            CompanyID = item.CompanyID,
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
                            ShortestPathCost = Math.Round(legDist, 2),
                            PathWarehouseIDs = new List<int> { sourceWh.WarehouseID, chosen.Warehouse.WarehouseID }
                        });

                        var updatedUsage = ComputeAllUsage(workingInventory);
                        wU = updatedUsage.whUsage;
                        cU = updatedUsage.compUsage;

                        if (cU[sourceKey].W + reservedComp[sourceKey].W + inc.Weight <= sourceAlloc.WeightAllocation &&
                            cU[sourceKey].V + reservedComp[sourceKey].V + inc.Volume <= sourceAlloc.VolumeAllocation &&
                            wU[sourceWh.WarehouseID].W + reservedWh[sourceWh.WarehouseID].W + inc.Weight <= sourceWh.MaxWeight &&
                            wU[sourceWh.WarehouseID].V + reservedWh[sourceWh.WarehouseID].V + inc.Volume <= sourceWh.MaxVolume)
                        {
                            sourceSucceeded = true;
                            break;
                        }
                    }

                    if (sourceSucceeded && sourceRelocCost < bestRelocCost)
                    {
                        bestRelocCost = sourceRelocCost;
                        bestSourceWh = sourceWh;
                        bestInv = workingInventory.Select(x => new WarehouseInventory
                        {
                            WarehouseID = x.WarehouseID,
                            ProductID = x.ProductID,
                            CompanyID = x.CompanyID,
                            Quantity = x.Quantity
                        }).ToList();
                        bestTrucks = new Dictionary<int, (long Weight, long Volume)>(truckRemaining);
                        bestAddedRelocs = relocations.Skip(masterRelocCount).ToList();
                    }
                }

                // Restore master state and commit only the lowest-cost winning sourceWh plan (if any)
                workingInventory = masterInvSnapshot;
                truckRemaining = masterTruckSnapshot;
                if (relocations.Count > masterRelocCount)
                    relocations.RemoveRange(masterRelocCount, relocations.Count - masterRelocCount);

                if (bestSourceWh != null && bestInv != null && bestTrucks != null && bestAddedRelocs != null)
                {
                    workingInventory = bestInv;
                    truckRemaining = bestTrucks;
                    relocations.AddRange(bestAddedRelocs);
                    var winKey = (bestSourceWh.WarehouseID, inc.CompanyID);
                    reservedWh[bestSourceWh.WarehouseID] = (reservedWh[bestSourceWh.WarehouseID].W + inc.Weight, reservedWh[bestSourceWh.WarehouseID].V + inc.Volume);
                    reservedComp[winKey] = (reservedComp[winKey].W + inc.Weight, reservedComp[winKey].V + inc.Volume);
                    return bestSourceWh;
                }

                return null;
            }

            foreach (var inc in incomingList)
            {
                // Loaded products must go into selected warehouses only; relocate existing stock out of selected warehouses if needed
                TryReserveOrRelocate(inc, warehouses, orderByDistanceFromSelected: false);
            }

            // Strictly allocate loaded incoming products only to the user's selected warehouses
            var dpWarehouses = warehouses.ToList();
            var dpWarehouseMap = dpWarehouses.ToDictionary(w => w.WarehouseID);
            var dpWarehouseDistMap = dpWarehouses.ToDictionary(w => w.WarehouseID, w => GetMinDistanceFromSelected(w.WarehouseID));
            var incomingCompanyIds = incomingList.Select(x => x.CompanyID).Distinct().ToHashSet();
            var dpCompanyAllocations = companyAllocations
                .Where(a => dpWarehouseMap.ContainsKey(a.WarehouseID) && incomingCompanyIds.Contains(a.CompanyID))
                .ToList();

            // Bottom-Up Sparse Multi-Dimensional DP over incoming products
            // Strictly enforces physical warehouse limits (MaxWeight, MaxVolume) and Company Quotas!
            var wIndexMap = new Dictionary<int, int>();
            for (int i = 0; i < dpWarehouses.Count; i++) wIndexMap[dpWarehouses[i].WarehouseID] = i;

            var cIndexMap = new Dictionary<(int, int), int>();
            for (int i = 0; i < dpCompanyAllocations.Count; i++)
                cIndexMap[(dpCompanyAllocations[i].WarehouseID, dpCompanyAllocations[i].CompanyID)] = i;

            var (initWMap, initCMap) = ComputeAllUsage(workingInventory);
            var overCapacityWarehouse = dpWarehouses.FirstOrDefault(warehouse =>
                initWMap[warehouse.WarehouseID].W > warehouse.MaxWeight ||
                initWMap[warehouse.WarehouseID].V > warehouse.MaxVolume);
            if (overCapacityWarehouse != null)
            {
                return Fail(
                    "ExistingInventoryExceedsCapacity",
                    $"Existing inventory at warehouse {overCapacityWarehouse.WarehouseID} exceeds its physical weight or volume capacity after legal relocation planning.");
            }

            long[] initWhArr = new long[dpWarehouses.Count * 2];
            long initTotalW = 0, initTotalV = 0;
            for (int i = 0; i < dpWarehouses.Count; i++)
            {
                var u = initWMap[dpWarehouses[i].WarehouseID];
                initWhArr[i * 2] = u.W;
                initWhArr[i * 2 + 1] = u.V;
                initTotalW += u.W;
                initTotalV += u.V;
            }

            long[] initCompArr = new long[dpCompanyAllocations.Count * 2];
            for (int i = 0; i < dpCompanyAllocations.Count; i++)
            {
                var a = dpCompanyAllocations[i];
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
                SelectedWarehouseCount = 0,
                FallbackDistance = 0,
                StrictQuotaCount = 0,
                TotalWeight = initTotalW,
                TotalVolume = initTotalV
            };

            var currentLayer = new Dictionary<string, DPState>
            {
                [CreateStateKey(initialState)] = initialState
            };
            long totalWhWeightCap = dpWarehouses.Sum(x => (long)x.MaxWeight);
            long totalWhVolumeCap = dpWarehouses.Sum(x => (long)x.MaxVolume);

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
                        var skipState = CreateNextState(state, -1, prod.Weight, prod.Volume, false, false, false, 0);
                        AddState(nextLayer, skipState);
                        generatedTransitions++;
                    }

                    foreach (var wh in dpWarehouses)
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

                        bool isSelected = selectedWarehouseIds.Contains(wh.WarehouseID);
                        double fallbackDist = isSelected ? 0 : dpWarehouseDistMap[wh.WarehouseID];
                        var allocState = CreateNextState(state, wh.WarehouseID, prod.Weight, prod.Volume, true, true, isSelected, fallbackDist);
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
                    bool anySelectedQuota = warehouses.Any(w => allocationMap.ContainsKey((w.WarehouseID, prod.CompanyID)));
                    var validWhNames = relocationWarehouses
                        .Where(w => allocationMap.ContainsKey((w.WarehouseID, prod.CompanyID)))
                        .Select(w => $"{w.WarehouseName} (#{w.WarehouseID})")
                        .ToList();
                    string validText = validWhNames.Count > 0
                        ? $" Warehouses with allocation for company {prod.CompanyID}: {string.Join(", ", validWhNames)}."
                        : string.Empty;
                    string reason = !anySelectedQuota
                        ? $"No WarehouseCompanyAllocation exists for company {prod.CompanyID} in the selected warehouse(s), so existing-stock relocation cannot make it legal for this warehouse (DB constraint).{validText}"
                        : "Selected warehouse(s) lack sufficient company quota or remaining capacity for this loaded product even after legal existing-stock relocation (or trucks lack remaining capacity to relocate existing stock).";
                    return Fail(
                        "NoFeasibleAllocation",
                        $"Product {prod.ProductName} (#{prod.ProductID}) cannot be placed in the selected warehouse(s). {reason}",
                        new List<int> { prod.ProductID },
                        new Dictionary<int, string> { [prod.ProductID] = reason }
                    );
                }

                maxStatesInLayer = Math.Max(maxStatesInLayer, nextLayer.Count);
                long whBeam = dpWarehouses.Count >= 4 ? 12000L : 30000L;
                long stateLimit = Math.Min(maxStatesPerLayer, whBeam);
                if (nextLayer.Count > stateLimit)
                {
                    wasPruned = true;
                    currentLayer = nextLayer.Values
                        .OrderByDescending(s => s.AllocatedCount)
                        .ThenByDescending(s => s.SelectedWarehouseCount)
                        .ThenBy(s => s.FallbackDistance)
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
                    var wh = dpWarehouseMap[whId];
                    bool isFallback = !selectedWarehouseIds.Contains(whId);
                    Warehouse? redirectedFrom = null;
                    if (isFallback)
                    {
                        redirectedFrom = warehouses
                            .OrderBy(sw => shortestDistances != null && shortestDistances.TryGetValue($"{sw.WarehouseID}->{whId}", out double d) && double.IsFinite(d) ? d : double.PositiveInfinity)
                            .ThenBy(sw => sw.WarehouseID)
                            .FirstOrDefault();
                    }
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
                        IsMandatory = inc.IsMandatory,
                        IsFallbackRelocation = isFallback,
                        RedirectedFromWarehouseID = redirectedFrom?.WarehouseID,
                        RedirectedFromWarehouseName = redirectedFrom?.WarehouseName ?? string.Empty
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
                    bool anySelectedQuota = warehouses.Any(w => allocationMap.ContainsKey((w.WarehouseID, product.CompanyID)));
                    reasons[productId] = !anySelectedQuota
                        ? $"No WarehouseCompanyAllocation exists for company {product.CompanyID} in the selected warehouse(s). Loaded products are strictly allocated to selected warehouses only."
                        : "Company quota or remaining capacity in the selected warehouse(s) is insufficient even after relocating existing stock (or remaining truck capacity cannot carry existing stock to relocate).";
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

            var usedFallbackWarehouseIds = warehouseAllocations
                .Select(a => a.WarehouseID)
                .Where(id => !selectedWarehouseIds.Contains(id))
                .ToHashSet();

            var reportedWarehouses = dpWarehouses
                .Where(w => selectedWarehouseIds.Contains(w.WarehouseID) || usedFallbackWarehouseIds.Contains(w.WarehouseID))
                .ToList();

            var warehouseCapacities = new List<WarehouseCapacityBreakdown>();
            long reportedWeightCap = 0;
            long reportedVolumeCap = 0;
            long reportedAfterWeight = 0;
            long reportedAfterVolume = 0;

            foreach (var wh in reportedWarehouses)
            {
                int i = wIndexMap[wh.WarehouseID];
                var before = beforeWhUsage[wh.WarehouseID];
                long afterW = bestState.WarehouseUsage[i * 2];
                long afterV = bestState.WarehouseUsage[i * 2 + 1];

                reportedWeightCap += wh.MaxWeight;
                reportedVolumeCap += wh.MaxVolume;
                reportedAfterWeight += afterW;
                reportedAfterVolume += afterV;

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

            decimal weightUtil = reportedWeightCap == 0 ? 0 : Math.Round((decimal)reportedAfterWeight / reportedWeightCap * 100, 2);
            decimal volumeUtil = reportedVolumeCap == 0 ? 0 : Math.Round((decimal)reportedAfterVolume / reportedVolumeCap * 100, 2);
            decimal balancedUtil = Math.Round(Math.Min(weightUtil, volumeUtil), 2);

            int fallbackAssignedCount = warehouseAllocations.Count(a => !selectedWarehouseIds.Contains(a.WarehouseID));
            string status = wasPruned ? "NearOptimal" : "Optimal";
            string msg = fallbackAssignedCount > 0
                ? $"All {productWarehouseMap.Count} incoming products allocated ({productWarehouseMap.Count - fallbackAssignedCount} in selected warehouses, {fallbackAssignedCount} relocated to eligible other warehouses within company and capacity limits)."
                : wasPruned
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
                TotalWarehouses = reportedWarehouses.Count,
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

        private static DPState CreateNextState(
            DPState previous,
            int warehouseID,
            int weight,
            int volume,
            bool allocated,
            bool strictQuota,
            bool isSelectedWarehouse,
            double fallbackDistance)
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
                SelectedWarehouseCount = previous.SelectedWarehouseCount + (allocated && isSelectedWarehouse ? 1 : 0),
                FallbackDistance = previous.FallbackDistance + (allocated && !isSelectedWarehouse ? fallbackDistance : 0),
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
                (state.AllocatedCount == existing.AllocatedCount && state.SelectedWarehouseCount > existing.SelectedWarehouseCount) ||
                (state.AllocatedCount == existing.AllocatedCount && state.SelectedWarehouseCount == existing.SelectedWarehouseCount && state.FallbackDistance < existing.FallbackDistance) ||
                (state.AllocatedCount == existing.AllocatedCount && state.SelectedWarehouseCount == existing.SelectedWarehouseCount && state.FallbackDistance == existing.FallbackDistance && CompareAssignments(state.Assignments, existing.Assignments) < 0))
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

            if (candidate.SelectedWarehouseCount != current.SelectedWarehouseCount)
                return candidate.SelectedWarehouseCount > current.SelectedWarehouseCount;

            if (candidate.FallbackDistance != current.FallbackDistance)
                return candidate.FallbackDistance < current.FallbackDistance;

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
