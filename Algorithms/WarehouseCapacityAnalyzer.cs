
//using LogiRoute.Models;

//namespace LogiRoute.Algorithms
//{
//    public class WarehouseCapacityAnalyzer
//    {
//        public (
//            bool Success,
//            string Message,
//            Dictionary<int, (long Weight, long Volume)> WarehouseUsage,
//            Dictionary<(int WarehouseID, int CompanyID), (long Weight, long Volume)> CompanyUsage
//        ) Analyze(
//            List<LogiRoute.Models.Warehouse> warehouses,
//            List<WarehouseCompanyAllocation> companyAllocations,
//            List<WarehouseInventory> inventory,
//            List<Product> products)
//        {
//            var warehouseUsage =
//                new Dictionary<int, (long Weight, long Volume)>();

//            var companyUsage =
//                new Dictionary<(int WarehouseID, int CompanyID), (long Weight, long Volume)>();

//            if (warehouses == null || companyAllocations == null ||
//                inventory == null || products == null)
//            {
//                return (false, "Input data cannot be null.",
//                    warehouseUsage, companyUsage);
//            }

//            // Validate duplicate IDs
//            if (warehouses.GroupBy(x => x.WarehouseID).Any(x => x.Count() > 1))
//                return (false, "Duplicate WarehouseID found.",
//                    warehouseUsage, companyUsage);

//            if (products.GroupBy(x => x.ProductID).Any(x => x.Count() > 1))
//                return (false, "Duplicate ProductID found.",
//                    warehouseUsage, companyUsage);

//            if (companyAllocations
//                .GroupBy(x => (x.WarehouseID, x.CompanyID))
//                .Any(x => x.Count() > 1))
//            {
//                return (false, "Duplicate company allocation found.",
//                    warehouseUsage, companyUsage);
//            }

//            var warehouseMap = warehouses.ToDictionary(x => x.WarehouseID);
//            var productMap = products.ToDictionary(x => x.ProductID);

//            var allocationMap = companyAllocations.ToDictionary(
//                x => (x.WarehouseID, x.CompanyID));

//            // Initialize warehouse usage
//            foreach (var warehouse in warehouses)
//            {
//                if (warehouse.MaxWeight < 0 || warehouse.MaxVolume < 0)
//                {
//                    return (false,
//                        $"Invalid capacity for Warehouse {warehouse.WarehouseID}.",
//                        warehouseUsage, companyUsage);
//                }

//                warehouseUsage[warehouse.WarehouseID] = (0, 0);
//            }

//            // Validate company allocations
//            foreach (var allocation in companyAllocations)
//            {
//                if (!warehouseMap.ContainsKey(allocation.WarehouseID))
//                {
//                    return (false,
//                        $"Warehouse {allocation.WarehouseID} not found.",
//                        warehouseUsage, companyUsage);
//                }

//                if (allocation.WeightAllocation < 0 ||
//                    allocation.VolumeAllocation < 0)
//                {
//                    return (false,
//                        "Company allocation cannot be negative.",
//                        warehouseUsage, companyUsage);
//                }

//                companyUsage[(allocation.WarehouseID, allocation.CompanyID)] = (0, 0);
//            }

//            // Company allocations cannot exceed warehouse capacity
//            foreach (var warehouse in warehouses)
//            {
//                long totalAllocatedWeight = companyAllocations
//                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
//                    .Sum(x => (long)x.WeightAllocation);

//                long totalAllocatedVolume = companyAllocations
//                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
//                    .Sum(x => (long)x.VolumeAllocation);

//                if (totalAllocatedWeight > warehouse.MaxWeight ||
//                    totalAllocatedVolume > warehouse.MaxVolume)
//                {
//                    return (false,
//                        $"Company allocations exceed total capacity of Warehouse {warehouse.WarehouseID}.",
//                        warehouseUsage, companyUsage);
//                }
//            }

//            // Calculate existing inventory usage
//            foreach (var item in inventory)
//            {
//                if (item.Quantity <= 0)
//                {
//                    return (false,
//                        $"Invalid quantity for Product {item.ProductID}.",
//                        warehouseUsage, companyUsage);
//                }

//                if (!warehouseMap.ContainsKey(item.WarehouseID))
//                {
//                    return (false,
//                        $"Warehouse {item.WarehouseID} is not selected or does not exist.",
//                        warehouseUsage, companyUsage);
//                }

//                if (!productMap.TryGetValue(item.ProductID, out var product))
//                {
//                    return (false,
//                        $"Product {item.ProductID} not found.",
//                        warehouseUsage, companyUsage);
//                }

//                if (product.Weight < 0 || product.Volume < 0)
//                {
//                    return (false,
//                        $"Invalid dimensions for Product {item.ProductID}.",
//                        warehouseUsage, companyUsage);
//                }

//                // Product table is the authoritative source of CompanyID
//                int companyID = product.CompanyID;

//                // Validate inventory company against product ownership
//                if (item.CompanyID != companyID)
//                {
//                    return (false,
//                        $"Company mismatch for Product {item.ProductID}. Product belongs to Company {companyID}, but inventory contains Company {item.CompanyID}.",
//                        warehouseUsage, companyUsage);
//                }

//                var key = (item.WarehouseID, companyID);

//                if (!allocationMap.ContainsKey(key))
//                {
//                    return (false,
//                        $"Company {companyID} has no dedicated allocation in Warehouse {item.WarehouseID}.",
//                        warehouseUsage, companyUsage);
//                }

//                long weight = (long)product.Weight * item.Quantity;
//                long volume = (long)product.Volume * item.Quantity;

//                var currentCompany = companyUsage[key];

//                companyUsage[key] = (
//                    currentCompany.Weight + weight,
//                    currentCompany.Volume + volume
//                );

//                var currentWarehouse = warehouseUsage[item.WarehouseID];

//                warehouseUsage[item.WarehouseID] = (
//                    currentWarehouse.Weight + weight,
//                    currentWarehouse.Volume + volume
//                );
//            }

//            // Validate company-specific capacity
//            foreach (var entry in companyUsage)
//            {
//                var allocation = allocationMap[entry.Key];

//                if (entry.Value.Weight > allocation.WeightAllocation ||
//                    entry.Value.Volume > allocation.VolumeAllocation)
//                {
//                    return (false,
//                        $"Existing inventory exceeds dedicated capacity for Company {entry.Key.CompanyID} in Warehouse {entry.Key.WarehouseID}.",
//                        warehouseUsage, companyUsage);
//                }
//            }

//            // Validate total warehouse capacity
//            foreach (var entry in warehouseUsage)
//            {
//                var warehouse = warehouseMap[entry.Key];

//                if (entry.Value.Weight > warehouse.MaxWeight ||
//                    entry.Value.Volume > warehouse.MaxVolume)
//                {
//                    return (false,
//                        $"Existing inventory exceeds total capacity of Warehouse {entry.Key}.",
//                        warehouseUsage, companyUsage);
//                }
//            }

//            return (
//                true,
//                "Warehouse and company capacities validated successfully.",
//                warehouseUsage,
//                companyUsage
//            );
//        }
//    }
//}
