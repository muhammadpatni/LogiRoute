namespace LogiRoute.Models
{
    public class RoutingAnalysisResult
    {
        public bool Success { get; set; }
        public bool IsCommitted { get; set; }
        public string Status { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;

        public long ExecutionMilliseconds { get; set; }
        public long CommitMilliseconds { get; set; }

        public int TotalVertices { get; set; }
        public int TotalEdges { get; set; }
        public long TotalOperations { get; set; }
        public int ShortestPairsCount { get; set; }
        public int ActiveTruckRoutesCount { get; set; }

        public double TotalRouteDistanceKm { get; set; }
        public double TotalRelocationDistanceKm { get; set; }
        public decimal EstimatedTotalCost { get; set; }
        public decimal CostPerKm { get; set; } = 150m;

        public string ProblemClassification { get; set; } = "Polynomial (All-Pairs Shortest Path)";
        public string GrowthCategory { get; set; } = "Cubic Polynomial";
        public string GrowthFormula { get; set; } = string.Empty;
        public string GrowthRate { get; set; } = "O(V^3)";
        public string TimeComplexity { get; set; } = "O(V^3 + T * K^2)";
        public string SpaceComplexity { get; set; } = "O(V^2)";

        public List<RoadEdge> RoadEdges { get; set; } = new();
        public List<Warehouse> GraphWarehouses { get; set; } = new();
        public List<string> UnreachableRoutes { get; set; } = new();
    }
}
