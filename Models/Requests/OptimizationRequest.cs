namespace LogiRoute.Models
{
    public class OptimizationRequest
    {
        public List<Product> Products { get; set; } = new();
        public List<Truck> Trucks { get; set; } = new();
        public List<Warehouse> Warehouses { get; set; } = new();
        public OptimizationOptionsRequest? Options { get; set; }
    }

    public class OptimizationOptionsRequest
    {
        public long MaxStatesPerLayer { get; set; } = 999999999999999999;
        public long MaxExecutionMilliseconds { get; set; } = 999999999999999999;
    }
}
