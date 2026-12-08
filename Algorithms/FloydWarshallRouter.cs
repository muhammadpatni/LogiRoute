using LogiRoute.Models;
using System.Diagnostics;

namespace LogiRoute.Algorithms
{
    public class FloydWarshallRouter
    {
        private const decimal DefaultCostPerKm = 150m;

        public RoutingAnalysisResult ComputeRoutes(
            OptimizationResult result,
            List<Warehouse> allWarehouses,
            List<RoadEdge> roadEdges)
        {
            var stopwatch = Stopwatch.StartNew();

            var warehouseLookup = allWarehouses
                .GroupBy(w => w.WarehouseID)
                .ToDictionary(g => g.Key, g => g.First());

            var graphNodes = new List<Warehouse>();
            var seenIds = new HashSet<int>();

            void AddNode(int id, Warehouse? source = null)
            {
                if (!seenIds.Add(id)) return;
                if (source != null)
                {
                    graphNodes.Add(source);
                }
                else if (warehouseLookup.TryGetValue(id, out var dbWh))
                {
                    graphNodes.Add(dbWh);
                }
                else
                {
                    graphNodes.Add(new Warehouse
                    {
                        WarehouseID = id,
                        WarehouseName = $"Warehouse #{id}"
                    });
                }
            }

            foreach (var w in result.Warehouses ?? new List<Warehouse>())
                AddNode(w.WarehouseID, w);

            var roadList = roadEdges ?? new List<RoadEdge>();
            if (roadList.Any(edge => edge.FromWarehouseID <= 0 || edge.ToWarehouseID <= 0 ||
                edge.FromWarehouseID == edge.ToWarehouseID || !double.IsFinite(edge.DistanceKM) || edge.DistanceKM <= 0))
            {
                stopwatch.Stop();
                var invalidRoadResult = new RoutingAnalysisResult
                {
                    Success = false,
                    Status = "InvalidRoadData",
                    Message = "Road distances must be finite values greater than zero.",
                    ExecutionMilliseconds = stopwatch.ElapsedMilliseconds
                };
                result.RoutingAnalysis = invalidRoadResult;
                return invalidRoadResult;
            }

            var edgeDistances = new Dictionary<(int FromID, int ToID), double>();
            foreach (var edge in roadList)
            {
                AddNode(edge.FromWarehouseID);
                AddNode(edge.ToWarehouseID);
                SetMinimumDistance(edgeDistances, (edge.FromWarehouseID, edge.ToWarehouseID), edge.DistanceKM);
                if (!edge.IsOneWay)
                    SetMinimumDistance(edgeDistances, (edge.ToWarehouseID, edge.FromWarehouseID), edge.DistanceKM);
            }

            graphNodes = graphNodes.OrderBy(node => node.WarehouseID).ToList();
            var allUniqueRoadEdges = roadList
                .GroupBy(edge => edge.IsOneWay
                    ? (From: edge.FromWarehouseID, To: edge.ToWarehouseID, OneWay: true)
                    : (From: Math.Min(edge.FromWarehouseID, edge.ToWarehouseID), To: Math.Max(edge.FromWarehouseID, edge.ToWarehouseID), OneWay: false))
                .Select(group => group.OrderBy(edge => edge.DistanceKM).ThenBy(edge => edge.RoadID).First())
                .OrderBy(edge => edge.FromWarehouseID)
                .ThenBy(edge => edge.ToWarehouseID)
                .Select(edge => new RoadEdge
                {
                    RoadID = edge.RoadID,
                    FromWarehouseID = edge.FromWarehouseID,
                    FromWarehouseName = warehouseLookup.TryGetValue(edge.FromWarehouseID, out var fromWarehouse)
                        ? fromWarehouse.WarehouseName : $"WH #{edge.FromWarehouseID}",
                    ToWarehouseID = edge.ToWarehouseID,
                    ToWarehouseName = warehouseLookup.TryGetValue(edge.ToWarehouseID, out var toWarehouse)
                        ? toWarehouse.WarehouseName : $"WH #{edge.ToWarehouseID}",
                    DistanceKM = edge.DistanceKM,
                    IsOneWay = edge.IsOneWay
                })
                .ToList();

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
                        var key = (graphNodes[i].WarehouseID, graphNodes[j].WarehouseID);
                        if (edgeDistances.TryGetValue(key, out double d))
                        {
                            dist[i, j] = d;
                            next[i, j] = j;
                        }
                        else
                        {
                            dist[i, j] = double.PositiveInfinity;
                            next[i, j] = -1;
                        }
                    }
                }
            }

            // Floyd-Warshall O(V^3) All-Pairs Shortest Path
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

            var graph = new FloydWarshallGraph(graphNodes, dist, next);

            RoutingAnalysisResult RouteFailure(string route)
            {
                stopwatch.Stop();
                var failure = new RoutingAnalysisResult
                {
                    Success = false,
                    IsCommitted = false,
                    Status = "RouteUnavailable",
                    Message = $"No road-graph path is available for {route}.",
                    ExecutionMilliseconds = stopwatch.ElapsedMilliseconds,
                    TotalVertices = n,
                    TotalEdges = allUniqueRoadEdges.Count,
                    UnreachableRoutes = new List<string> { route },
                    RoadEdges = allUniqueRoadEdges,
                    GraphWarehouses = graphNodes
                };
                result.RoutingAnalysis = failure;
                return failure;
            }

            string NameOf(int whId) =>
                graphNodes.FirstOrDefault(w => w.WarehouseID == whId)?.WarehouseName
                ?? $"Warehouse #{whId}";

            // Populate shortest paths & costs on all relocations
            foreach (var rel in result.Relocations ?? new List<RelocationDetail>())
            {
                double cost = graph.GetDistance(rel.SourceWarehouseID, rel.DestinationWarehouseID);
                var path = graph.GetPath(rel.SourceWarehouseID, rel.DestinationWarehouseID);
                if (!double.IsFinite(cost) || path.Count == 0)
                    return RouteFailure($"relocation from warehouse {rel.SourceWarehouseID} to {rel.DestinationWarehouseID}");

                rel.SourceWarehouseName = NameOf(rel.SourceWarehouseID);
                rel.DestinationWarehouseName = NameOf(rel.DestinationWarehouseID);
                rel.ShortestPathCost = Math.Round(cost, 2);
                rel.PathWarehouseIDs = path;
            }

            var activeNodeIds = new HashSet<int>((result.Warehouses ?? new List<Warehouse>()).Select(w => w.WarehouseID));

            // Populate fallback shortest path details on redirected incoming allocations
            foreach (var alloc in result.WarehouseAllocations ?? new List<ProductWarehouseAssignment>())
            {
                if (!alloc.IsFallbackRelocation || !alloc.RedirectedFromWarehouseID.HasValue) continue;
                int fromWh = alloc.RedirectedFromWarehouseID.Value;
                double distFallback = graph.GetDistance(fromWh, alloc.WarehouseID);
                var pathFallback = graph.GetPath(fromWh, alloc.WarehouseID);
                if (double.IsFinite(distFallback) && pathFallback.Count > 0)
                {
                    alloc.FallbackDistanceKM = Math.Round(distFallback, 2);
                    alloc.FallbackPathWarehouseIDs = pathFallback;
                    alloc.RedirectedFromWarehouseName = NameOf(fromWh);
                    foreach (int nodeId in pathFallback) activeNodeIds.Add(nodeId);
                }
            }

            // Build shortest route & leg-by-leg breakdown for every truck/container
            foreach (var truck in result.Trucks ?? new List<TruckResult>())
            {
                truck.TruckRelocations = (result.Relocations ?? new List<RelocationDetail>())
                    .Where(r => r.TruckID == truck.TruckID)
                    .ToList();

                var deliveryStops = (truck.TargetWarehouseIDs ?? new List<int>())
                    .Distinct()
                    .ToList();

                var orderedTargets = graph.OrderTruckStopsPrecedenceAware(deliveryStops, truck.TruckRelocations);

                var compactTargets = new List<(int WarehouseId, string Action)>();
                foreach (var stop in orderedTargets)
                {
                    if (compactTargets.Count == 0 || compactTargets[^1].WarehouseId != stop.WarehouseId)
                    {
                        compactTargets.Add(stop);
                    }
                    else if (!compactTargets[^1].Action.Contains(stop.Action))
                    {
                        compactTargets[^1] = (stop.WarehouseId, $"{compactTargets[^1].Action} + {stop.Action}");
                    }
                }

                var fullPath = new List<int>();
                var legs = new List<RouteLeg>();
                double totalDist = 0;

                if (compactTargets.Count > 0)
                {
                    fullPath.Add(compactTargets[0].WarehouseId);
                    activeNodeIds.Add(compactTargets[0].WarehouseId);

                    for (int i = 0; i < compactTargets.Count - 1; i++)
                    {
                        int fromId = compactTargets[i].WarehouseId;
                        int toId = compactTargets[i + 1].WarehouseId;

                        double legDist = graph.GetDistance(fromId, toId);
                        var path = graph.GetPath(fromId, toId);

                        if (!double.IsFinite(legDist) || path.Count == 0)
                            return RouteFailure($"truck {truck.TruckID} route from warehouse {fromId} to {toId}");

                        totalDist += legDist;
                        for (int p = 1; p < path.Count; p++)
                        {
                            fullPath.Add(path[p]);
                            activeNodeIds.Add(path[p]);
                        }

                        legs.Add(new RouteLeg
                        {
                            StepNumber = i + 1,
                            FromWarehouseID = fromId,
                            FromWarehouseName = NameOf(fromId),
                            ToWarehouseID = toId,
                            ToWarehouseName = NameOf(toId),
                            DistanceKM = Math.Round(legDist, 2),
                            LegCost = Math.Round((decimal)legDist * DefaultCostPerKm, 2),
                            PathWarehouseIDs = path,
                            ActionType = compactTargets[i + 1].Action
                        });
                    }
                }

                truck.ShortestRouteWarehouseIDs = fullPath;
                truck.ShortestRouteDistance = Math.Round(totalDist, 2);
                truck.EstimatedRouteCost = Math.Round((decimal)totalDist * DefaultCostPerKm, 2);
                truck.RouteLegs = legs;
            }

            result.ShortestDistances = graph.AllPairDistances;

            // Keep map graph focused on selected + active transit warehouses so the visual map is clean and readable
            var displayNodes = graphNodes.Where(w => activeNodeIds.Contains(w.WarehouseID)).ToList();
            var displayEdges = allUniqueRoadEdges
                .Where(e => activeNodeIds.Contains(e.FromWarehouseID) && activeNodeIds.Contains(e.ToWarehouseID))
                .ToList();

            stopwatch.Stop();

            double totalRouteDist = Math.Round((result.Trucks ?? new List<TruckResult>()).Sum(t => t.ShortestRouteDistance), 2);
            double totalRelocDist = Math.Round((result.Relocations ?? new List<RelocationDetail>()).Sum(r => r.ShortestPathCost), 2);

            var analysis = new RoutingAnalysisResult
            {
                Success = true,
                IsCommitted = false,
                Status = "RoutesComputed",
                Message = $"Floyd-Warshall shortest paths computed across {n} warehouse nodes and {allUniqueRoadEdges.Count} road links.",
                ExecutionMilliseconds = stopwatch.ElapsedMilliseconds,
                TotalVertices = n,
                TotalEdges = allUniqueRoadEdges.Count,
                TotalOperations = totalOps,
                ShortestPairsCount = graph.AllPairDistances.Count,
                ActiveTruckRoutesCount = (result.Trucks ?? new List<TruckResult>()).Count(t => t.ShortestRouteWarehouseIDs.Count > 0),
                TotalRouteDistanceKm = totalRouteDist,
                TotalRelocationDistanceKm = totalRelocDist,
                CostPerKm = DefaultCostPerKm,
                EstimatedTotalCost = Math.Round((decimal)totalRouteDist * DefaultCostPerKm, 2),
                ProblemClassification = "Polynomial (All-Pairs Shortest Path)",
                GrowthCategory = "Cubic Polynomial",
                GrowthFormula = $"{totalOps:N0} finite Floyd-Warshall relaxation candidates",
                GrowthRate = "O(V^3) for all-pairs shortest paths",
                TimeComplexity = "O(V^3 + T × K^2 log K + L)",
                SpaceComplexity = "O(V^2 + L)",
                RoadEdges = displayEdges,
                GraphWarehouses = displayNodes
            };

            result.RoutingAnalysis = analysis;
            return analysis;
        }

        private static void SetMinimumDistance(
            Dictionary<(int FromID, int ToID), double> distances,
            (int FromID, int ToID) key,
            double distance)
        {
            if (!distances.TryGetValue(key, out double current) || distance < current)
                distances[key] = distance;
        }

        private class FloydWarshallGraph
        {
            private readonly List<Warehouse> _warehouses;
            private readonly Dictionary<int, int> _idToIdx = new();
            private readonly double[,] _dist;
            private readonly int[,] _next;
            public Dictionary<string, double> AllPairDistances { get; } = new();

            public FloydWarshallGraph(List<Warehouse> warehouses, double[,] dist, int[,] next)
            {
                _warehouses = warehouses;
                _dist = dist;
                _next = next;

                for (int i = 0; i < warehouses.Count; i++)
                    _idToIdx[warehouses[i].WarehouseID] = i;

                for (int i = 0; i < warehouses.Count; i++)
                {
                    for (int j = 0; j < warehouses.Count; j++)
                    {
                        if (!double.IsPositiveInfinity(_dist[i, j]))
                        {
                            AllPairDistances[$"{warehouses[i].WarehouseID}->{warehouses[j].WarehouseID}"] =
                                Math.Round(_dist[i, j], 2);
                        }
                    }
                }
            }

            public double GetDistance(int fromId, int toId)
            {
                if (!_idToIdx.TryGetValue(fromId, out int i) || !_idToIdx.TryGetValue(toId, out int j))
                    return double.PositiveInfinity;
                return _dist[i, j];
            }

            public List<int> GetPath(int fromId, int toId)
            {
                var path = new List<int>();
                if (!_idToIdx.TryGetValue(fromId, out int u) || !_idToIdx.TryGetValue(toId, out int v))
                    return path;
                if (double.IsPositiveInfinity(_dist[u, v]))
                    return path;

                path.Add(_warehouses[u].WarehouseID);
                int guard = 0;
                while (u != v && guard++ <= _warehouses.Count)
                {
                    u = _next[u, v];
                    if (u < 0) break;
                    path.Add(_warehouses[u].WarehouseID);
                }
                return path;
            }

            public List<int> OrderStopsNearestNeighbor(List<int> stops)
            {
                if (stops.Count <= 1) return new List<int>(stops);

                var remaining = new List<int>(stops);
                var ordered = new List<int> { remaining[0] };
                int current = remaining[0];
                remaining.RemoveAt(0);

                while (remaining.Count > 0)
                {
                    int nextStop = remaining
                        .OrderBy(nxt => GetDistance(current, nxt))
                        .ThenBy(nxt => nxt)
                        .First();
                    ordered.Add(nextStop);
                    current = nextStop;
                    remaining.Remove(nextStop);
                }

                return ordered;
            }

            public List<(int WarehouseId, string Action)> OrderTruckStopsPrecedenceAware(
                List<int> deliveryStops,
                List<RelocationDetail> relocations)
            {
                if (relocations.Count == 0)
                {
                    return OrderStopsNearestNeighbor(deliveryStops)
                        .Select(id => (id, "Delivery"))
                        .ToList();
                }

                var deliverySet = new HashSet<int>(deliveryStops);
                int relocCount = relocations.Count;

                // Exact branch-and-bound for compact stop sets, nearest-neighbor fallback for large sets
                int distinctCount = deliverySet
                    .Concat(relocations.Select(r => r.SourceWarehouseID))
                    .Concat(relocations.Select(r => r.DestinationWarehouseID))
                    .Distinct()
                    .Count();

                if (distinctCount > 10 || relocCount > 10)
                {
                    return OrderTruckStopsGreedy(deliverySet, relocations);
                }

                List<(int WarehouseId, string Action)>? bestTour = null;
                double bestDist = double.PositiveInfinity;
                int visitedNodes = 0;
                const int maxSearchNodes = 10000;

                var currentTour = new List<(int WarehouseId, string Action)>();
                var remainingDeliveries = new HashSet<int>(deliverySet);
                var pickedRelocs = new bool[relocCount];
                var droppedRelocs = new bool[relocCount];
                int remainingTasks = remainingDeliveries.Count + relocCount * 2;

                void Search(int currentWh, double currentDist)
                {
                    if (visitedNodes >= maxSearchNodes || currentDist >= bestDist)
                        return;
                    visitedNodes++;

                    if (remainingTasks == 0)
                    {
                        bestDist = currentDist;
                        bestTour = new List<(int WarehouseId, string Action)>(currentTour);
                        return;
                    }

                    // Candidate next warehouses: any remaining delivery, unpicked reloc source, or picked-but-undropped reloc dest
                    var candidates = new SortedSet<int>(remainingDeliveries);
                    for (int k = 0; k < relocCount; k++)
                    {
                        if (!pickedRelocs[k]) candidates.Add(relocations[k].SourceWarehouseID);
                        else if (!droppedRelocs[k]) candidates.Add(relocations[k].DestinationWarehouseID);
                    }

                    var orderedCandidates = currentWh < 0
                        ? candidates.ToList()
                        : candidates
                            .Select(wh => (Wh: wh, Dist: GetDistance(currentWh, wh)))
                            .Where(x => double.IsFinite(x.Dist))
                            .OrderBy(x => x.Dist)
                            .ThenBy(x => x.Wh)
                            .Select(x => x.Wh)
                            .ToList();

                    foreach (int nextWh in orderedCandidates)
                    {
                        if (nextWh == currentWh) continue;
                        double stepDist = currentWh < 0 ? 0d : GetDistance(currentWh, nextWh);
                        if (currentDist + stepDist >= bestDist) continue;

                        bool didDelivery = remainingDeliveries.Remove(nextWh);
                        var droppedHere = new List<int>();
                        var pickedHere = new List<int>();

                        for (int k = 0; k < relocCount; k++)
                        {
                            if (pickedRelocs[k] && !droppedRelocs[k] && relocations[k].DestinationWarehouseID == nextWh)
                            {
                                droppedRelocs[k] = true;
                                droppedHere.Add(k);
                            }
                        }

                        for (int k = 0; k < relocCount; k++)
                        {
                            if (!pickedRelocs[k] && relocations[k].SourceWarehouseID == nextWh)
                            {
                                pickedRelocs[k] = true;
                                pickedHere.Add(k);
                            }
                        }

                        int completedNow = (didDelivery ? 1 : 0) + droppedHere.Count + pickedHere.Count;
                        if (completedNow > 0)
                        {
                            var actions = new List<string>();
                            if (didDelivery) actions.Add("Delivery");
                            if (droppedHere.Count > 0) actions.Add("RelocationDropoff");
                            if (pickedHere.Count > 0) actions.Add("RelocationPickup");

                            currentTour.Add((nextWh, string.Join(" + ", actions)));
                            remainingTasks -= completedNow;

                            Search(nextWh, currentDist + stepDist);

                            remainingTasks += completedNow;
                            currentTour.RemoveAt(currentTour.Count - 1);
                        }

                        foreach (int k in pickedHere) pickedRelocs[k] = false;
                        foreach (int k in droppedHere) droppedRelocs[k] = false;
                        if (didDelivery) remainingDeliveries.Add(nextWh);
                    }
                }

                Search(-1, 0d);

                return bestTour ?? OrderTruckStopsGreedy(deliverySet, relocations);
            }

            private List<(int WarehouseId, string Action)> OrderTruckStopsGreedy(
                HashSet<int> deliverySet,
                List<RelocationDetail> relocations)
            {
                var result = new List<(int WarehouseId, string Action)>();
                var remainingDeliveries = new HashSet<int>(deliverySet);
                var pickedRelocs = new bool[relocations.Count];
                var droppedRelocs = new bool[relocations.Count];
                int currentWh = -1;

                while (remainingDeliveries.Count > 0 || pickedRelocs.Any(p => !p) || droppedRelocs.Any(d => !d))
                {
                    var candidates = new SortedSet<int>(remainingDeliveries);
                    for (int k = 0; k < relocations.Count; k++)
                    {
                        if (!pickedRelocs[k]) candidates.Add(relocations[k].SourceWarehouseID);
                        else if (!droppedRelocs[k]) candidates.Add(relocations[k].DestinationWarehouseID);
                    }

                    candidates.Remove(currentWh);
                    if (candidates.Count == 0) break;

                    int nextWh = currentWh < 0
                        ? candidates.First()
                        : candidates.OrderBy(w => GetDistance(currentWh, w)).ThenBy(w => w).First();

                    var actions = new List<string>();
                    if (remainingDeliveries.Remove(nextWh)) actions.Add("Delivery");

                    bool anyDropped = false;
                    for (int k = 0; k < relocations.Count; k++)
                    {
                        if (pickedRelocs[k] && !droppedRelocs[k] && relocations[k].DestinationWarehouseID == nextWh)
                        {
                            droppedRelocs[k] = true;
                            anyDropped = true;
                        }
                    }
                    if (anyDropped) actions.Add("RelocationDropoff");

                    bool anyPicked = false;
                    for (int k = 0; k < relocations.Count; k++)
                    {
                        if (!pickedRelocs[k] && relocations[k].SourceWarehouseID == nextWh)
                        {
                            pickedRelocs[k] = true;
                            anyPicked = true;
                        }
                    }
                    if (anyPicked) actions.Add("RelocationPickup");

                    if (actions.Count > 0)
                        result.Add((nextWh, string.Join(" + ", actions)));

                    currentWh = nextWh;
                }

                return result;
            }
        }
    }
}
