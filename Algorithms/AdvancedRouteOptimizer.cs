using LogiRoute.Models;
using LogiRoute.Models;
using System.Diagnostics;

namespace LogiRoute.Algorithms
{
    /// <summary>
    /// Advanced Travel Optimization using Floyd-Warshall All-Pairs Shortest Path
    /// - Computes O(V^3) shortest paths between all warehouse pairs
    /// - Optimizes truck routes with relocation stops
    /// - Minimizes travel cost and distance for complete shipment
    /// </summary>
    public class AdvancedRouteOptimizer
    {
        private const decimal CostPerKm = 150m;

        private class FloydGraph
        {
            private readonly List<Warehouse> _nodes;
            private readonly double[,] _dist;
            private readonly int[,] _next;

            public FloydGraph(List<Warehouse> nodes, double[,] dist, int[,] next)
            {
                _nodes = nodes;
                _dist = dist;
                _next = next;
            }

            public double Distance(int fromIdx, int toIdx) => _dist[fromIdx, toIdx];
            public int Next(int fromIdx, int toIdx) => _next[fromIdx, toIdx];
            public List<int> GetPath(int fromId, int toId)
            {
                var fromIdx = _nodes.FindIndex(w => w.WarehouseID == fromId);
                var toIdx = _nodes.FindIndex(w => w.WarehouseID == toId);

                if (fromIdx < 0 || toIdx < 0 || double.IsPositiveInfinity(_dist[fromIdx, toIdx]))
                    return new List<int>();

                var path = new List<int> { fromId };
                int current = fromIdx;

                while (current != toIdx)
                {
                    int next = _next[current, toIdx];
                    if (next < 0 || next >= _nodes.Count) break;

                    current = next;
                    path.Add(_nodes[current].WarehouseID);
                }

                return path;
            }

            public List<int> OrderStopsByNearestNeighbor(List<int> stops)
            {
                if (stops.Count == 0) return stops;
                if (stops.Count == 1) return stops;

                var ordered = new List<int> { stops[0] };
                var remaining = new HashSet<int>(stops.Skip(1));

                while (remaining.Count > 0)
                {
                    int lastStop = ordered[^1];
                    var lastIdx = _nodes.FindIndex(w => w.WarehouseID == lastStop);

                    int nearest = remaining.OrderBy(r =>
                    {
                        int rIdx = _nodes.FindIndex(w => w.WarehouseID == r);
                        return _dist[lastIdx, rIdx];
                    }).First();

                    ordered.Add(nearest);
                    remaining.Remove(nearest);
                }

                return ordered;
            }

            public Dictionary<string, double> AllPairDistances
            {
                get
                {
                    var result = new Dictionary<string, double>();
                    for (int i = 0; i < _nodes.Count; i++)
                    {
                        for (int j = 0; j < _nodes.Count; j++)
                        {
                            if (i != j && double.IsFinite(_dist[i, j]))
                            {
                                string key = $"{_nodes[i].WarehouseID}_{_nodes[j].WarehouseID}";
                                result[key] = _dist[i, j];
                            }
                        }
                    }
                    return result;
                }
            }
        }

        public (bool Success, string Message, RoutingAnalysisResult Analysis) OptimizeRoutes(
            OptimizationResult containerResult,
            List<Warehouse> allWarehouses,
            List<RoadEdge> roadEdges,
            List<RelocationDetail> relocations = null)
        {
            var stopwatch = Stopwatch.StartNew();
            relocations ??= new List<RelocationDetail>();

            // ============================================================
            // 1. BUILD GRAPH
            // ============================================================

            var warehouseLookup = allWarehouses
                .GroupBy(w => w.WarehouseID)
                .ToDictionary(g => g.Key, g => g.First());

            var graphNodes = new List<Warehouse>();
            var seenIds = new HashSet<int>();

            void AddNode(int id)
            {
                if (!seenIds.Add(id)) return;
                if (warehouseLookup.TryGetValue(id, out var wh))
                    graphNodes.Add(wh);
                else
                    graphNodes.Add(new Warehouse
                    {
                        WarehouseID = id,
                        WarehouseName = $"Warehouse #{id}"
                    });
            }

            // Add selected warehouses
            foreach (var w in containerResult.Warehouses ?? new List<Warehouse>())
                AddNode(w.WarehouseID);

            // Add warehouses from roads
            foreach (var edge in roadEdges ?? new List<RoadEdge>())
            {
                AddNode(edge.FromWarehouseID);
                AddNode(edge.ToWarehouseID);
            }

            graphNodes = graphNodes.OrderBy(n => n.WarehouseID).ToList();

            // ============================================================
            // 2. INITIALIZE DISTANCE MATRICES
            // ============================================================

            int n = graphNodes.Count;
            double[,] dist = new double[n, n];
            int[,] next = new int[n, n];

            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    if (i == j)
                    {
                        dist[i, j] = 0;
                        next[i, j] = j;
                    }
                    else
                    {
                        dist[i, j] = double.PositiveInfinity;
                        next[i, j] = -1;
                    }
                }
            }

            // Add edges from road data
            foreach (var edge in roadEdges ?? new List<RoadEdge>())
            {
                int fromIdx = graphNodes.FindIndex(w => w.WarehouseID == edge.FromWarehouseID);
                int toIdx = graphNodes.FindIndex(w => w.WarehouseID == edge.ToWarehouseID);

                if (fromIdx >= 0 && toIdx >= 0)
                {
                    if (edge.DistanceKM < dist[fromIdx, toIdx])
                    {
                        dist[fromIdx, toIdx] = edge.DistanceKM;
                        next[fromIdx, toIdx] = toIdx;
                    }

                    if (!edge.IsOneWay && edge.DistanceKM < dist[toIdx, fromIdx])
                    {
                        dist[toIdx, fromIdx] = edge.DistanceKM;
                        next[toIdx, fromIdx] = fromIdx;
                    }
                }
            }

            // ============================================================
            // 3. FLOYD-WARSHALL: ALL-PAIRS SHORTEST PATH O(V^3)
            // ============================================================

            long totalOps = 0;
            for (int k = 0; k < n; k++)
            {
                for (int i = 0; i < n; i++)
                {
                    if (double.IsPositiveInfinity(dist[i, k])) continue;

                    for (int j = 0; j < n; j++)
                    {
                        if (double.IsPositiveInfinity(dist[k, j])) continue;

                        totalOps++;
                        double candidate = dist[i, k] + dist[k, j];

                        if (candidate < dist[i, j])
                        {
                            dist[i, j] = candidate;
                            next[i, j] = next[i, k];
                        }
                    }
                }
            }

            var graph = new FloydGraph(graphNodes, dist, next);

            // ============================================================
            // 4. PROCESS RELOCATIONS
            // ============================================================

            foreach (var rel in relocations)
            {
                var path = graph.GetPath(rel.SourceWarehouseID, rel.DestinationWarehouseID);
                double cost = graph.Distance(rel.SourceWarehouseID, rel.DestinationWarehouseID);

                if (double.IsPositiveInfinity(cost))
                {
                    stopwatch.Stop();
                    return (false, $"No route found for relocation from {rel.SourceWarehouseID} to {rel.DestinationWarehouseID}",
                        new RoutingAnalysisResult { Success = false, Status = "RouteNotFound" });
                }

                rel.PathWarehouseIDs = path;
                rel.ShortestPathCost = cost;
                rel.SourceWarehouseName = graphNodes.FirstOrDefault(w => w.WarehouseID == rel.SourceWarehouseID)?.WarehouseName ?? "WH";
                rel.DestinationWarehouseName = graphNodes.FirstOrDefault(w => w.WarehouseID == rel.DestinationWarehouseID)?.WarehouseName ?? "WH";
            }

            // ============================================================
            // 5. OPTIMIZE TRUCK ROUTES
            // ============================================================

            var activeNodes = new HashSet<int>();

            foreach (var truck in containerResult.Trucks ?? new List<TruckResult>())
            {
                var deliveryStops = (truck.TargetWarehouseIDs ?? new List<int>()).Distinct().ToList();
                var relocStops = relocations.Where(r => r.TruckID == truck.TruckID).ToList();

                // Combine and optimize stops
                var allStops = new List<(int WhID, string Action)>();

                if (deliveryStops.Count > 0)
                {
                    var optimizedDeliveries = graph.OrderStopsByNearestNeighbor(deliveryStops);
                    foreach (int stop in optimizedDeliveries)
                        allStops.Add((stop, "Delivery"));
                }

                foreach (var rel in relocStops)
                {
                    allStops.Add((rel.SourceWarehouseID, "RelocationPickup"));
                    allStops.Add((rel.DestinationWarehouseID, "RelocationDropoff"));
                }

                // Merge consecutive stops at same warehouse
                var compactStops = new List<(int WhID, string Action)>();
                foreach (var stop in allStops)
                {
                    if (compactStops.Count == 0 || compactStops[^1].WhID != stop.WhID)
                        compactStops.Add(stop);
                    else
                        compactStops[^1] = (stop.WhID, $"{compactStops[^1].Action}/{stop.Action}");
                }

                // Build route with legs
                var fullPath = new List<int>();
                var legs = new List<RouteLegInternal>();
                double totalDist = 0;

                if (compactStops.Count > 0)
                {
                    fullPath.Add(compactStops[0].WhID);
                    activeNodes.Add(compactStops[0].WhID);

                    for (int i = 0; i < compactStops.Count - 1; i++)
                    {
                        int from = compactStops[i].WhID;
                        int to = compactStops[i + 1].WhID;

                        var legPath = graph.GetPath(from, to);
                        double legDist = graph.Distance(from, to);

                        if (double.IsPositiveInfinity(legDist))
                        {
                            stopwatch.Stop();
                            return (false, $"No route for truck {truck.TruckID} from WH{from} to WH{to}",
                                new RoutingAnalysisResult { Success = false, Status = "RouteNotFound" });
                        }

                        totalDist += legDist;

                        for (int p = 1; p < legPath.Count; p++)
                        {
                            fullPath.Add(legPath[p]);
                            activeNodes.Add(legPath[p]);
                        }

                        var fromWh = graphNodes.FirstOrDefault(w => w.WarehouseID == from)?.WarehouseName ?? "WH";
                        var toWh = graphNodes.FirstOrDefault(w => w.WarehouseID == to)?.WarehouseName ?? "WH";

                        legs.Add(new RouteLegInternal
                        {
                            StepNumber = i + 1,
                            FromWarehouseID = from,
                            FromWarehouseName = fromWh,
                            ToWarehouseID = to,
                            ToWarehouseName = toWh,
                            DistanceKM = Math.Round(legDist, 2),
                            LegCost = Math.Round((decimal)legDist * CostPerKm, 2),
                            PathWarehouseIDs = legPath,
                            ActionType = compactStops[i + 1].Action
                        });
                    }
                }

                truck.ShortestRouteWarehouseIDs = fullPath;
                truck.ShortestRouteDistance = Math.Round(totalDist, 2);
                truck.EstimatedRouteCost = Math.Round((decimal)totalDist * CostPerKm, 2);
                truck.RouteLegs = legs.Select(l => new Models.RouteLeg
                {
                    StepNumber = l.StepNumber,
                    FromWarehouseID = l.FromWarehouseID,
                    FromWarehouseName = l.FromWarehouseName,
                    ToWarehouseID = l.ToWarehouseID,
                    ToWarehouseName = l.ToWarehouseName,
                    DistanceKM = l.DistanceKM,
                    LegCost = l.LegCost,
                    PathWarehouseIDs = l.PathWarehouseIDs,
                    ActionType = l.ActionType
                }).ToList();
            }

            stopwatch.Stop();

            var analysis = new RoutingAnalysisResult
            {
                Success = true,
                IsCommitted = false,
                Status = "RoutesOptimized",
                Message = $"Floyd-Warshall computed {n} warehouse nodes; {(roadEdges?.Count ?? 0)} road links.",
                ExecutionMilliseconds = stopwatch.ElapsedMilliseconds,
                TotalVertices = n,
                TotalEdges = roadEdges?.Count ?? 0,
                TotalOperations = totalOps,
                ActiveTruckRoutesCount = (containerResult.Trucks ?? new List<TruckResult>()).Count(t => t.RouteLegs.Count > 0)
            };

            containerResult.RoutingAnalysis = analysis;
            return (true, "Route optimization completed successfully.", analysis);
        }

        private class RouteLegInternal
        {
            public int StepNumber { get; set; }
            public int FromWarehouseID { get; set; }
            public string FromWarehouseName { get; set; } = string.Empty;
            public int ToWarehouseID { get; set; }
            public string ToWarehouseName { get; set; } = string.Empty;
            public double DistanceKM { get; set; }
            public decimal LegCost { get; set; }
            public List<int> PathWarehouseIDs { get; set; } = new();
            public string ActionType { get; set; } = string.Empty;
        }
    }
}
