namespace LogiRoute.Models
{
    public class RoadEdge
    {
        public string RoadID { get; set; } = string.Empty;
        public bool IsOneWay { get; set; }
        public int FromWarehouseID { get; set; }
        public string FromWarehouseName { get; set; } = string.Empty;
        public int ToWarehouseID { get; set; }
        public string ToWarehouseName { get; set; } = string.Empty;
        public double DistanceKM { get; set; }
    }
}
