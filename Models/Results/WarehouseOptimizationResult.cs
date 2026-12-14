namespace LogiRoute.Models
{
    public class WarehouseOptimizationResult
    {
        public bool Success { get; set; }
        public bool IsOptimal { get; set; }
        public string Status { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;

        public long ExecutionMilliseconds { get; set; }

        public int ProcessedProducts { get; set; }
        public int TotalIncomingProducts { get; set; }
        public int TotalWarehouses { get; set; }
        public int TotalCompanies { get; set; }
        public int AllocatedCount { get; set; }
        public int UnallocatedCount { get; set; }
        public Dictionary<int, string> UnallocatedProductReasons { get; set; } = new();
        public int RelocationCount { get; set; }

        public long GeneratedTransitions { get; set; }
        public int MaxStatesInLayer { get; set; }
        public int FinalStateCount { get; set; }
        public string GrowthCalculation { get; set; } = string.Empty;
        public string AlgorithmUsed { get; set; } = string.Empty;
        public string ComplexityClass { get; set; } = string.Empty;

        public decimal WeightUtilizationPercent { get; set; }
        public decimal VolumeUtilizationPercent { get; set; }
        public decimal BalancedUtilizationPercent { get; set; }

        public string ProblemClassification { get; set; } = "Sparse multi-dimensional dynamic programming";
        public string GrowthCategory { get; set; } = "State-dependent";
        public string GrowthFormula { get; set; } = string.Empty;
        public string GrowthRate { get; set; } = string.Empty;
        public string TimeComplexity { get; set; } = string.Empty;
        public string SpaceComplexity { get; set; } = string.Empty;
        public double Log10PossibleAssignments { get; set; }
        public string ApproximatePossibleAssignments { get; set; } = string.Empty;

        public List<WarehouseCapacityBreakdown> WarehouseCapacities { get; set; } = new();
    }

    public class WarehouseCapacityBreakdown
    {
        public int WarehouseID { get; set; }
        public string WarehouseName { get; set; } = string.Empty;
        public long MaxWeight { get; set; }
        public long MaxVolume { get; set; }
        public long BeforeWeight { get; set; }
        public long BeforeVolume { get; set; }
        public long AfterWeight { get; set; }
        public long AfterVolume { get; set; }
        public long RemainingWeight { get; set; }
        public long RemainingVolume { get; set; }
        public decimal WeightUtilizationPercent { get; set; }
        public decimal VolumeUtilizationPercent { get; set; }
        public int IncomingAssignedCount { get; set; }
        public int RelocatedOutCount { get; set; }
        public int RelocatedInCount { get; set; }
    }
}
