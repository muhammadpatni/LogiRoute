namespace LogiRoute.Models
{
    public class TruckResult
    {
        public int TruckID { get; set; }
        public string? TruckName { get; set; }

        public int MaxWeight { get; set; }
        public int MaxVolume { get; set; }

        public int UsedWeight { get; set; }
        public int UsedVolume { get; set; }

        public int RemainingWeight { get; set; }
        public int RemainingVolume { get; set; }

        public decimal TotalValue { get; set; }

        public decimal WeightUtilizationPercent { get; set; }
        public decimal VolumeUtilizationPercent { get; set; }

        public List<AllocatedProductResult> Products { get; set; } = new();

        // Truck-wise warehouses & relocation plan
        public List<int> TargetWarehouseIDs { get; set; } = new();
        public List<RelocationDetail> TruckRelocations { get; set; } = new();
        public List<int> ShortestRouteWarehouseIDs { get; set; } = new();
        public double ShortestRouteDistance { get; set; }
        public decimal EstimatedRouteCost { get; set; }
        public List<RouteLeg> RouteLegs { get; set; } = new();
    }

    public class RouteLeg
    {
        public int StepNumber { get; set; }
        public int FromWarehouseID { get; set; }
        public string FromWarehouseName { get; set; } = string.Empty;
        public int ToWarehouseID { get; set; }
        public string ToWarehouseName { get; set; } = string.Empty;
        public double DistanceKM { get; set; }
        public decimal LegCost { get; set; }
        public List<int> PathWarehouseIDs { get; set; } = new();
        public string ActionType { get; set; } = "Delivery";
    }

    public class RelocationDetail
    {
        public int ProductID { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int CompanyID { get; set; }
        public int Weight { get; set; }
        public int Volume { get; set; }
        public decimal Value { get; set; }
        public int Quantity { get; set; }

        public int SourceWarehouseID { get; set; }
        public string SourceWarehouseName { get; set; } = string.Empty;
        public int DestinationWarehouseID { get; set; }
        public string DestinationWarehouseName { get; set; } = string.Empty;
        public List<int> PossibleDestinationWarehouseIDs { get; set; } = new();

        public int TruckID { get; set; }
        public double ShortestPathCost { get; set; }
        public List<int> PathWarehouseIDs { get; set; } = new();
    }

    public class ProductWarehouseAssignment
    {
        public int ProductID { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int CompanyID { get; set; }
        public int WarehouseID { get; set; }
        public string WarehouseName { get; set; } = string.Empty;
        public int TruckID { get; set; }
        public int Weight { get; set; }
        public int Volume { get; set; }
        public decimal Value { get; set; }
        public bool IsMandatory { get; set; }
        public bool IsFallbackRelocation { get; set; }
        public int? RedirectedFromWarehouseID { get; set; }
        public string RedirectedFromWarehouseName { get; set; } = string.Empty;
        public List<int> FallbackPathWarehouseIDs { get; set; } = new();
        public double FallbackDistanceKM { get; set; }
    }
}
