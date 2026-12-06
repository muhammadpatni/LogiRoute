namespace LogiRoute.Models
{
    public class OptimizationResult
    {
        public bool Success { get; set; }
        public bool IsOptimal { get; set; }

        public string Status { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string ShipmentID { get; set; } = string.Empty;

        public decimal TotalValue { get; set; }

        public decimal WeightUtilizationPercent { get; set; }
        public decimal VolumeUtilizationPercent { get; set; }
        public decimal BalancedUtilizationPercent { get; set; }

        public long ExecutionMilliseconds { get; set; }

        public int ProcessedProducts { get; set; }
        public int TotalProducts { get; set; }

        public int TotalTrucks { get; set; }
        public long GeneratedTransitions { get; set; }
        public int MaxStatesInLayer { get; set; }
        public int FinalStateCount { get; set; }

        public List<TruckResult> Trucks { get; set; } = new();
        public List<int> UnassignedOptionalProductIds { get; set; } = new();

        public string GrowthFormula { get; set; } = string.Empty;
        public string GrowthRate { get; set; } = string.Empty;
        public string ProblemClassification { get; set; } = "Sparse capacity-state dynamic programming";
        public string GrowthCategory { get; set; } = "State-dependent";
        public double Log10PossibleAssignments { get; set; }
        public string ApproximatePossibleAssignments { get; set; } = string.Empty;

        public List<Warehouse> Warehouses { get; set; } = new();

        // Endpoint 2: Warehouse DP & Relocation output fields
        public Dictionary<int, int> ProductWarehouseMap { get; set; } = new();
        public List<ProductWarehouseAssignment> WarehouseAllocations { get; set; } = new();
        public List<int> UnallocatedProductIds { get; set; } = new();
        public Dictionary<int, string> UnallocatedProductReasons { get; set; } = new();
        public List<RelocationDetail> Relocations { get; set; } = new();
        public WarehouseOptimizationResult? WarehouseAnalysis { get; set; }

        // Endpoint 3: Floyd-Warshall Routing & Database Commit output fields
        public Dictionary<string, double> ShortestDistances { get; set; } = new();
        public RoutingAnalysisResult? RoutingAnalysis { get; set; }
        public bool IsCommitted { get; set; }
    }
}
