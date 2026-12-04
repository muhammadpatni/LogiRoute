
//using LogiRoute.Models;

//namespace LogiRoute.Algorithms.Warehouse
//{
//    public class InventoryRelocationOptimizer
//    {
//        public static (bool Success, string Message, List<WarehouseInventory> UpdatedInventory, List<(int ProductID, int SourceWarehouseID, int DestinationWarehouseID, int CompanyID, int Quantity, int TruckID)> Relocations, List<TruckResult> UpdatedTrucks) Optimize(List<WarehouseInventory> inventory, List<Product> products, List<LogiRoute.Models.Warehouse> warehouses, List<WarehouseCompanyAllocation> companyAllocations, List<TruckResult> trucks)
//        {
//            var updatedInventory = inventory?
//                .Select(x => new WarehouseInventory
//                {
//                    WarehouseID = x.WarehouseID,
//                    ProductID = x.ProductID,
//                    CompanyID = x.CompanyID,
//                    Quantity = x.Quantity
//                }).ToList() ?? new();

//            // Incoming products unload hone ke baad trucks ki
//            // full capacity relocation ke liye available hogi.
//            var updatedTrucks = trucks?
//                .Select(x => new TruckResult
//                {
//                    TruckID = x.TruckID,
//                    TruckName = x.TruckName,

//                    MaxWeight = x.MaxWeight,
//                    MaxVolume = x.MaxVolume,

//                    UsedWeight = 0,
//                    UsedVolume = 0,

//                    RemainingWeight = x.MaxWeight,
//                    RemainingVolume = x.MaxVolume,

//                    TotalValue = x.TotalValue,
//                    WeightUtilizationPercent = 0,
//                    VolumeUtilizationPercent = 0,

//                    Products = new()
//                }).ToList() ?? new();

//            var relocations = new List<(
//                int ProductID,
//                int SourceWarehouseID,
//                int DestinationWarehouseID,
//                int CompanyID,
//                int Quantity,
//                int TruckID)>();

//            if (inventory == null || products == null ||
//                warehouses == null || companyAllocations == null ||
//                trucks == null)
//            {
//                return (false, "Input data cannot be null.",
//                    updatedInventory, relocations, updatedTrucks);
//            }

//            if (warehouses.Count == 0)
//                return (false, "No warehouses selected.",
//                    updatedInventory, relocations, updatedTrucks);

//            if (updatedTrucks.Count == 0)
//                return (false, "No existing trucks available for relocation.",
//                    updatedInventory, relocations, updatedTrucks);

//            if (warehouses.GroupBy(x => x.WarehouseID).Any(g => g.Count() > 1))
//                return (false, "Duplicate warehouse IDs found.",
//                    updatedInventory, relocations, updatedTrucks);

//            if (products.GroupBy(x => x.ProductID).Any(g => g.Count() > 1))
//                return (false, "Duplicate product IDs found.",
//                    updatedInventory, relocations, updatedTrucks);

//            if (companyAllocations.GroupBy(x => new { x.WarehouseID, x.CompanyID })
//                .Any(g => g.Count() > 1))
//            {
//                return (false, "Duplicate company allocations found.",
//                    updatedInventory, relocations, updatedTrucks);
//            }

//            var warehouseMap = warehouses.ToDictionary(x => x.WarehouseID);
//            var productMap = products.ToDictionary(x => x.ProductID);

//            var allocationMap = companyAllocations.ToDictionary(
//                x => (x.WarehouseID, x.CompanyID));

//            // Validate total company allocations against warehouse capacity.
//            foreach (var warehouse in warehouses)
//            {
//                var allocations = companyAllocations
//                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
//                    .ToList();

//                if (allocations.Sum(x => (long)x.WeightAllocation) > warehouse.MaxWeight ||
//                    allocations.Sum(x => (long)x.VolumeAllocation) > warehouse.MaxVolume)
//                {
//                    return (false,
//                        $"Company allocations exceed total capacity of warehouse {warehouse.WarehouseID}.",
//                        updatedInventory, relocations, updatedTrucks);
//                }
//            }

//            // Validate inventory records.
//            foreach (var item in updatedInventory)
//            {
//                if (item.Quantity <= 0)
//                    return (false, $"Invalid quantity for product {item.ProductID}.",
//                        updatedInventory, relocations, updatedTrucks);

//                if (!warehouseMap.ContainsKey(item.WarehouseID))
//                    return (false, $"Warehouse {item.WarehouseID} is not selected.",
//                        updatedInventory, relocations, updatedTrucks);

//                if (!productMap.TryGetValue(item.ProductID, out var product))
//                    return (false, $"Product {item.ProductID} does not exist.",
//                        updatedInventory, relocations, updatedTrucks);

//                if (product.CompanyID != item.CompanyID)
//                    return (false, $"Company mismatch for product {item.ProductID}.",
//                        updatedInventory, relocations, updatedTrucks);

//                if (!allocationMap.ContainsKey((item.WarehouseID, item.CompanyID)))
//                    return (false,
//                        $"Company {item.CompanyID} has no allocation in warehouse {item.WarehouseID}.",
//                        updatedInventory, relocations, updatedTrucks);

//                if (product.Weight < 0 || product.Volume < 0)
//                    return (false, $"Invalid dimensions for product {item.ProductID}.",
//                        updatedInventory, relocations, updatedTrucks);
//            }

//            // Calculate current warehouse and company usage.
//            var warehouseWeight = warehouses.ToDictionary(
//                x => x.WarehouseID, x => 0L);

//            var warehouseVolume = warehouses.ToDictionary(
//                x => x.WarehouseID, x => 0L);

//            var companyWeight = new Dictionary<(int WarehouseID, int CompanyID), long>();
//            var companyVolume = new Dictionary<(int WarehouseID, int CompanyID), long>();

//            foreach (var allocation in companyAllocations)
//            {
//                var key = (allocation.WarehouseID, allocation.CompanyID);
//                companyWeight[key] = 0;
//                companyVolume[key] = 0;
//            }

//            foreach (var item in updatedInventory)
//            {
//                var product = productMap[item.ProductID];

//                long weight = (long)product.Weight * item.Quantity;
//                long volume = (long)product.Volume * item.Quantity;

//                warehouseWeight[item.WarehouseID] += weight;
//                warehouseVolume[item.WarehouseID] += volume;

//                var key = (item.WarehouseID, item.CompanyID);

//                companyWeight[key] += weight;
//                companyVolume[key] += volume;
//            }

//            // Relocate inventory where an existing capacity violation exists.
//            foreach (var sourceWarehouse in warehouses)
//            {
//                var sourceID = sourceWarehouse.WarehouseID;

//                foreach (var sourceAllocation in companyAllocations
//                    .Where(x => x.WarehouseID == sourceID))
//                {
//                    var companyID = sourceAllocation.CompanyID;
//                    var companyKey = (sourceID, companyID);

//                    long companyWeightOver = Math.Max(
//                        0, companyWeight[companyKey] - sourceAllocation.WeightAllocation);

//                    long companyVolumeOver = Math.Max(
//                        0, companyVolume[companyKey] - sourceAllocation.VolumeAllocation);

//                    long warehouseWeightOver = Math.Max(
//                        0, warehouseWeight[sourceID] - sourceWarehouse.MaxWeight);

//                    long warehouseVolumeOver = Math.Max(
//                        0, warehouseVolume[sourceID] - sourceWarehouse.MaxVolume);

//                    if (companyWeightOver == 0 && companyVolumeOver == 0 &&
//                        warehouseWeightOver == 0 && warehouseVolumeOver == 0)
//                    {
//                        continue;
//                    }

//                    var sourceItems = updatedInventory
//                        .Where(x => x.WarehouseID == sourceID &&
//                                    x.CompanyID == companyID &&
//                                    x.Quantity > 0)
//                        .OrderByDescending(x =>
//                            (long)productMap[x.ProductID].Weight +
//                            productMap[x.ProductID].Volume)
//                        .ToList();

//                    foreach (var sourceItem in sourceItems)
//                    {
//                        if (companyWeightOver == 0 && companyVolumeOver == 0 &&
//                            warehouseWeightOver == 0 && warehouseVolumeOver == 0)
//                        {
//                            break;
//                        }

//                        var product = productMap[sourceItem.ProductID];

//                        foreach (var destination in warehouses
//                            .Where(x => x.WarehouseID != sourceID))
//                        {
//                            if (!allocationMap.TryGetValue(
//                                (destination.WarehouseID, companyID),
//                                out var destinationAllocation))
//                            {
//                                continue;
//                            }

//                            var destinationID = destination.WarehouseID;
//                            var destinationKey = (destinationID, companyID);

//                            long availableCompanyWeight =
//                                destinationAllocation.WeightAllocation -
//                                companyWeight[destinationKey];

//                            long availableCompanyVolume =
//                                destinationAllocation.VolumeAllocation -
//                                companyVolume[destinationKey];

//                            long availableWarehouseWeight =
//                                destination.MaxWeight - warehouseWeight[destinationID];

//                            long availableWarehouseVolume =
//                                destination.MaxVolume - warehouseVolume[destinationID];

//                            if (availableCompanyWeight < 0 ||
//                                availableCompanyVolume < 0 ||
//                                availableWarehouseWeight < 0 ||
//                                availableWarehouseVolume < 0)
//                            {
//                                continue;
//                            }

//                            long availableWeight = Math.Min(
//                                availableCompanyWeight, availableWarehouseWeight);

//                            long availableVolume = Math.Min(
//                                availableCompanyVolume, availableWarehouseVolume);

//                            // Calculate required quantity to remove source overcapacity.
//                            long requiredQuantity = 0;

//                            if (companyWeightOver > 0 && product.Weight > 0)
//                                requiredQuantity = Math.Max(requiredQuantity,
//                                    (companyWeightOver + product.Weight - 1) / product.Weight);

//                            if (companyVolumeOver > 0 && product.Volume > 0)
//                                requiredQuantity = Math.Max(requiredQuantity,
//                                    (companyVolumeOver + product.Volume - 1) / product.Volume);

//                            if (warehouseWeightOver > 0 && product.Weight > 0)
//                                requiredQuantity = Math.Max(requiredQuantity,
//                                    (warehouseWeightOver + product.Weight - 1) / product.Weight);

//                            if (warehouseVolumeOver > 0 && product.Volume > 0)
//                                requiredQuantity = Math.Max(requiredQuantity,
//                                    (warehouseVolumeOver + product.Volume - 1) / product.Volume);

//                            if (requiredQuantity <= 0)
//                                continue;

//                            requiredQuantity = Math.Min(
//                                requiredQuantity, sourceItem.Quantity);

//                            // Destination capacity limits the movable quantity.
//                            long destinationQuantity = long.MaxValue;

//                            if (product.Weight > 0)
//                                destinationQuantity = Math.Min(
//                                    destinationQuantity,
//                                    availableWeight / product.Weight);

//                            if (product.Volume > 0)
//                                destinationQuantity = Math.Min(
//                                    destinationQuantity,
//                                    availableVolume / product.Volume);

//                            if (product.Weight == 0 && product.Volume == 0)
//                                destinationQuantity = sourceItem.Quantity;

//                            int quantityToMove = (int)Math.Min(
//                                requiredQuantity, destinationQuantity);

//                            if (quantityToMove <= 0)
//                                continue;

//                            long moveWeight = (long)product.Weight * quantityToMove;
//                            long moveVolume = (long)product.Volume * quantityToMove;

//                            // Find an available truck after unloading.
//                            var truck = updatedTrucks.FirstOrDefault(t =>
//                                t.RemainingWeight >= moveWeight &&
//                                t.RemainingVolume >= moveVolume);

//                            if (truck == null)
//                                continue;

//                            // Decrease source inventory.
//                            sourceItem.Quantity -= quantityToMove;

//                            // Increase or create destination inventory.
//                            var destinationItem = updatedInventory.FirstOrDefault(x =>
//                                x.WarehouseID == destinationID &&
//                                x.ProductID == sourceItem.ProductID &&
//                                x.CompanyID == companyID);

//                            if (destinationItem == null)
//                            {
//                                updatedInventory.Add(new WarehouseInventory
//                                {
//                                    WarehouseID = destinationID,
//                                    ProductID = sourceItem.ProductID,
//                                    CompanyID = companyID,
//                                    Quantity = quantityToMove
//                                });
//                            }
//                            else
//                            {
//                                destinationItem.Quantity += quantityToMove;
//                            }

//                            // Update source usage.
//                            warehouseWeight[sourceID] -= moveWeight;
//                            warehouseVolume[sourceID] -= moveVolume;

//                            companyWeight[companyKey] -= moveWeight;
//                            companyVolume[companyKey] -= moveVolume;

//                            // Update destination usage.
//                            warehouseWeight[destinationID] += moveWeight;
//                            warehouseVolume[destinationID] += moveVolume;

//                            companyWeight[destinationKey] += moveWeight;
//                            companyVolume[destinationKey] += moveVolume;

//                            // Reserve truck capacity.
//                            truck.UsedWeight += (int)moveWeight;
//                            truck.UsedVolume += (int)moveVolume;

//                            truck.RemainingWeight -= (int)moveWeight;
//                            truck.RemainingVolume -= (int)moveVolume;

//                            relocations.Add((
//                                sourceItem.ProductID,
//                                sourceID,
//                                destinationID,
//                                companyID,
//                                quantityToMove,
//                                truck.TruckID));

//                            // Recalculate source overcapacity.
//                            companyWeightOver = Math.Max(
//                                0, companyWeight[companyKey] -
//                                sourceAllocation.WeightAllocation);

//                            companyVolumeOver = Math.Max(
//                                0, companyVolume[companyKey] -
//                                sourceAllocation.VolumeAllocation);

//                            warehouseWeightOver = Math.Max(
//                                0, warehouseWeight[sourceID] -
//                                sourceWarehouse.MaxWeight);

//                            warehouseVolumeOver = Math.Max(
//                                0, warehouseVolume[sourceID] -
//                                sourceWarehouse.MaxVolume);

//                            if (companyWeightOver == 0 && companyVolumeOver == 0 &&
//                                warehouseWeightOver == 0 && warehouseVolumeOver == 0)
//                            {
//                                break;
//                            }
//                        }
//                    }
//                }
//            }

//            // Remove inventory records whose quantity became zero.
//            updatedInventory.RemoveAll(x => x.Quantity <= 0);

//            // Final warehouse capacity validation.
//            foreach (var warehouse in warehouses)
//            {
//                if (warehouseWeight[warehouse.WarehouseID] > warehouse.MaxWeight ||
//                    warehouseVolume[warehouse.WarehouseID] > warehouse.MaxVolume)
//                {
//                    return (false,
//                        $"Unable to resolve total capacity violation in warehouse {warehouse.WarehouseID}.",
//                        updatedInventory, relocations, updatedTrucks);
//                }
//            }

//            // Final company allocation validation.
//            foreach (var allocation in companyAllocations)
//            {
//                var key = (allocation.WarehouseID, allocation.CompanyID);

//                if (companyWeight[key] > allocation.WeightAllocation ||
//                    companyVolume[key] > allocation.VolumeAllocation)
//                {
//                    return (false,
//                        $"Unable to resolve company capacity violation. Warehouse: {allocation.WarehouseID}, Company: {allocation.CompanyID}.",
//                        updatedInventory, relocations, updatedTrucks);
//                }
//            }

//            return (
//                true,
//                relocations.Count == 0
//                    ? "No existing inventory relocation was required."
//                    : "Inventory relocation completed successfully.",
//                updatedInventory,
//                relocations,
//                updatedTrucks
//            );
//        }
//    }
//}
