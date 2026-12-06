namespace LogiRoute.Models
{
    public class GetDataRequest
    {
        public string tablename { get; set; } = string.Empty;
        public string? Whereclause { get; set; } = string.Empty;
    }
}
