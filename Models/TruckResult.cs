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
    }
}
