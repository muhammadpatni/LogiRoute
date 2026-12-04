//namespace LogiRoute.Models
//{ 
//     public class WarehouseOptimizationResult
//{
//    public bool Success { get; set; }
//    public bool IsOptimal { get; set; }

//    public string Status { get; set; } = string.Empty;
//    public string Message { get; set; } = string.Empty;

//    // Incoming products assigned to warehouses.
//    public List<WarehouseProductAllocationResult> Allocations { get; set; } = new();

//    // Products that could not be allocated.
//    public List<UnallocatedWarehouseProductResult> UnallocatedProducts { get; set; } = new();

//    // Complete inventory after allocation and relocation.
//    public List<WarehouseInventoryResult> FinalInventory { get; set; } = new();

//    // Warehouse-wise capacity usage.
//    public List<WarehouseCapacityResult> WarehouseCapacities { get; set; } = new();

//    // Company-wise capacity usage inside each warehouse.
//    public List<CompanyWarehouseCapacityResult> CompanyCapacities { get; set; } = new();

//    // Existing inventory relocation details.
//    public List<InventoryRelocationResult> Relocations { get; set; } = new();

//    // Truck capacity and relocation usage.
//    public List<RelocationTruckResult> Trucks { get; set; } = new();

//    // DP statistics.
//    public long GeneratedTransitions { get; set; }
//    public int MaxStatesInLayer { get; set; }

//    // Overall utilization.
//    public decimal WeightUtilizationPercent { get; set; }
//    public decimal VolumeUtilizationPercent { get; set; }
//    public decimal BalancedUtilizationPercent { get; set; }

//    public long ExecutionMilliseconds { get; set; }

//    public int TotalIncomingProducts { get; set; }
//    public int AllocatedProducts { get; set; }
//    public int UnallocatedProductCount { get; set; }
//    public int TotalRelocatedUnits { get; set; }
//}

//public class WarehouseProductAllocationResult
//{
//    public int ProductID { get; set; }
//    public string ProductName { get; set; } = string.Empty;
//    public int CompanyID { get; set; }
//    public int WarehouseID { get; set; }
//    public string WarehouseName { get; set; } = string.Empty;

//    public decimal Value { get; set; }
//    public int Weight { get; set; }
//    public int Volume { get; set; }
//    public bool IsMandatory { get; set; }
//}

//public class UnallocatedWarehouseProductResult
//{
//    public int ProductID { get; set; }
//    public string ProductName { get; set; } = string.Empty;
//    public int CompanyID { get; set; }

//    public int Weight { get; set; }
//    public int Volume { get; set; }
//    public bool IsMandatory { get; set; }

//    public string Reason { get; set; } = string.Empty;
//}

//public class WarehouseInventoryResult
//{
//    public int WarehouseID { get; set; }
//    public string WarehouseName { get; set; } = string.Empty;

//    public int ProductID { get; set; }
//    public string ProductName { get; set; } = string.Empty;

//    public int CompanyID { get; set; }
//    public int Quantity { get; set; }

//    public long TotalWeight { get; set; }
//    public long TotalVolume { get; set; }

//    public bool IsIncomingProduct { get; set; }
//}

//public class WarehouseCapacityResult
//{
//    public int WarehouseID { get; set; }
//    public string WarehouseName { get; set; } = string.Empty;

//    public long MaxWeight { get; set; }
//    public long UsedWeight { get; set; }
//    public long RemainingWeight { get; set; }

//    public long MaxVolume { get; set; }
//    public long UsedVolume { get; set; }
//    public long RemainingVolume { get; set; }

//    public decimal WeightUtilizationPercent { get; set; }
//    public decimal VolumeUtilizationPercent { get; set; }
//}

//public class CompanyWarehouseCapacityResult
//{
//    public int WarehouseID { get; set; }
//    public string WarehouseName { get; set; } = string.Empty;

//    public int CompanyID { get; set; }

//    public long AllocatedWeight { get; set; }
//    public long UsedWeight { get; set; }
//    public long RemainingWeight { get; set; }

//    public long AllocatedVolume { get; set; }
//    public long UsedVolume { get; set; }
//    public long RemainingVolume { get; set; }
//}

//public class InventoryRelocationResult
//{
//    public int ProductID { get; set; }
//    public string ProductName { get; set; } = string.Empty;

//    public int CompanyID { get; set; }

//    public int SourceWarehouseID { get; set; }
//    public string SourceWarehouseName { get; set; } = string.Empty;

//    public int DestinationWarehouseID { get; set; }
//    public string DestinationWarehouseName { get; set; } = string.Empty;

//    public int Quantity { get; set; }

//    public long TotalWeight { get; set; }
//    public long TotalVolume { get; set; }

//    public int TruckID { get; set; }
//}

//public class RelocationTruckResult
//{
//    public int TruckID { get; set; }
//    public string TruckName { get; set; } = string.Empty;

//    public int MaxWeight { get; set; }
//    public int MaxVolume { get; set; }

//    public long UsedWeight { get; set; }
//    public long UsedVolume { get; set; }

//    public long RemainingWeight { get; set; }
//    public long RemainingVolume { get; set; }

//    public int RelocationCount { get; set; }
//}
//}
