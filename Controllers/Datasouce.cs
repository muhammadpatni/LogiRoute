using LogiRoute.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;

namespace LogiRoute.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class Datasouce : ControllerBase
    {

        [HttpPost]
        public IActionResult getdata([FromBody] GetData getdata)
        {
            try
            {
                DataTable dt = DbManagement.GetData(getdata.tablename, getdata.Whereclause);
                var result = dt.AsEnumerable()
                     .Select(row => dt.Columns.Cast<DataColumn>()
                         .ToDictionary(
                             col => col.ColumnName,
                             col => row[col] == DBNull.Value
                                 ? null
                                 : row[col]
                         ))
                     .ToList();

                return Ok(result);
            }
            catch (SqlException ex)
            {
                return StatusCode(500, new
                {
                    Message = "Database error occured",
                    Error = ex.Message
                });
            }
        }
        
        [HttpPost("Optimize")]
        public ActionResult<OptimizationResult> Optimize([FromBody] OptimizationRequest request)
        {
            if (request == null)
            {
                return BadRequest(new
                {
                    Success = false,
                    Message = "Request body is required."
                });
            }

            if (request.Products == null || request.Trucks == null)
            {
                return BadRequest(new
                {
                    Success = false,
                    Message = "Products and Trucks are required."
                });
            }

            var options = new ContainerOptimizer.OptimizerOptions
            {
                MaxStatesPerLayer =
                    request.Options?.MaxStatesPerLayer ?? 250000,

                MaxExecutionMilliseconds =
                    request.Options?.MaxExecutionMilliseconds ?? 30000
            };
            var _optimizer = new ContainerOptimizer();

            OptimizationResult result = _optimizer.Optimize(
                request.Products,
                request.Trucks,
                options
            );

            if (!result.Success)
            {
                return BadRequest(result);
            }

            result.Warehouses = request.Warehouses;
            return Ok(result);
        }
    }



}
