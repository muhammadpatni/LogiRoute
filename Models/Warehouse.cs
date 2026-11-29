namespace LogiRoute.Models
{
    public class Warehouse
    {
        public int WarehouseID { get; set; }

        public string WarehouseName { get; set; } = string.Empty;

        public int MaxWeight { get; set; }
       
        public int MaxVolume { get; set; }
    }
}
