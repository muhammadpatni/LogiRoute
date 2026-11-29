using LogiRoute.Models;
using System.Diagnostics;

public class ContainerOptimizer
{
    // ---------------------------------------
    // Growth Calculation
    // ---------------------------------------

    private static void CalculateGrowth(
        List<Product> products,
        int truckCount,
        OptimizationResult result)
    {
        int mandatoryCount = products.Count(p => p.IsMandatory);
        int optionalCount = products.Count - mandatoryCount;

        // Mandatory: T choices
        // Optional: T choices + 1 skip choice
        //
        // Total = T^M * (T + 1)^O

        double log10 = 0;

        if (mandatoryCount > 0)
            log10 += mandatoryCount * Math.Log10(truckCount);

        if (optionalCount > 0)
            log10 += optionalCount * Math.Log10(truckCount + 1);

        result.GrowthFormula =
            $"{truckCount}^{mandatoryCount} * ({truckCount} + 1)^{optionalCount}";

        result.GrowthRate =
            $"O({truckCount}^{mandatoryCount} * ({truckCount} + 1)^{optionalCount})";

        result.ProblemClassification = "NP-Hard";

        result.GrowthCategory = "Exponential";

        result.Log10PossibleAssignments = log10;

        result.ApproximatePossibleAssignments =
            $"Approximately 10^{log10:F2}";
    }

    // ---------------------------------------
    // Configuration
    // ---------------------------------------

    public class OptimizerOptions
    {
        public long MaxStatesPerLayer { get; set; } = 250000;

        public long MaxExecutionMilliseconds { get; set; } = 30000;
    }

    // ---------------------------------------
    // Internal DP Classes
    // ---------------------------------------

    private class DPState
    {
        // [W1, V1, W2, V2, ...]

        public int[] Usage { get; set; } = Array.Empty<int>();

        public decimal TotalValue { get; set; }

        public PathNode? Path { get; set; }
    }

    private class PathNode
    {
        public PathNode? Parent { get; set; }

        public int ProductID { get; set; }

        public int TruckID { get; set; }
    }

    // ---------------------------------------
    // Main Optimization Function
    // ---------------------------------------

    public OptimizationResult Optimize(
        List<Product> products,
        List<Truck> trucks,
        OptimizerOptions? options = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        options ??= new OptimizerOptions();

        // One result object is used throughout optimization.
        OptimizationResult result = new OptimizationResult();

        OptimizationResult Failure(string status, string message)
        {
            stopwatch.Stop();

            result.Success = false;
            result.IsOptimal = false;
            result.Status = status;
            result.Message = message;
            result.ExecutionMilliseconds = stopwatch.ElapsedMilliseconds;

            return result;
        }

        // ---------------------------------------
        // 1. Validate Input
        // ---------------------------------------

        if (products == null || trucks == null)
            return Failure("InvalidInput", "Products and trucks are required.");

        if (trucks.Count == 0)
            return Failure("InvalidInput", "At least one truck is required.");

        if (options.MaxStatesPerLayer < 1 ||
            options.MaxExecutionMilliseconds < 1)
        {
            return Failure(
                "InvalidOptions",
                "State and time limits must be greater than zero."
            );
        }

        if (products.Any(p => p == null))
            return Failure("InvalidInput", "Products cannot contain null entries.");

        if (trucks.Any(t => t == null))
            return Failure("InvalidInput", "Trucks cannot contain null entries.");

        if (products.Select(p => p.ProductID).Distinct().Count() != products.Count)
            return Failure("InvalidInput", "Duplicate ProductID found.");

        if (trucks.Select(t => t.TruckID).Distinct().Count() != trucks.Count)
            return Failure("InvalidInput", "Duplicate TruckID found.");

        if (products.Any(p => p.Weight < 0 || p.Volume < 0))
            return Failure(
                "InvalidInput",
                "Product weight and volume cannot be negative."
            );

        if (trucks.Any(t => t.MaxWeight <= 0 || t.MaxVolume <= 0))
        {
            return Failure(
                "InvalidInput",
                "Truck capacities must be greater than zero."
            );
        }

        // ---------------------------------------
        // 2. Sort Input
        // ---------------------------------------

        products = products
            .OrderByDescending(p => p.IsMandatory)
            .ThenBy(p => p.ProductID)
            .ToList();

        trucks = trucks
            .OrderBy(t => t.TruckID)
            .ToList();

        int productCount = products.Count;
        int truckCount = trucks.Count;

        // ---------------------------------------
        // 3. Calculate Growth Before DP
        // ---------------------------------------

        result.TotalProducts = productCount;
        result.TotalTrucks = truckCount;

        CalculateGrowth(
            products,
            truckCount,
            result
        );

        // ---------------------------------------
        // 4. Create Initial DP State
        // ---------------------------------------

        int[] initialUsage = new int[truckCount * 2];

        DPState initialState = new DPState
        {
            Usage = initialUsage,
            TotalValue = 0,
            Path = null
        };

        Dictionary<string, DPState> currentDP = new()
        {
            [CreateKey(initialUsage)] = initialState
        };

        int maxStatesInLayer = 1;
        int processedProducts = 0;

        long generatedTransitions = 0;

        // ---------------------------------------
        // 5. Process Products Bottom-Up
        // ---------------------------------------

        for (int productIndex = 0;
             productIndex < productCount;
             productIndex++)
        {
            Product product = products[productIndex];

            Dictionary<string, DPState> nextDP = new();

            foreach (var currentEntry in currentDP)
            {
                // Check execution time
                if (stopwatch.ElapsedMilliseconds >=
                    options.MaxExecutionMilliseconds)
                {
                    return Failure(
                        "TimeLimitReached",
                        "Execution time limit reached. Optimal solution is not guaranteed."
                    );
                }

                DPState state = currentEntry.Value;

                // ---------------------------------------
                // 5A. Try Assigning Product to Each Truck
                // ---------------------------------------

                for (int truckIndex = 0;
                     truckIndex < truckCount;
                     truckIndex++)
                {
                    generatedTransitions++;

                    Truck truck = trucks[truckIndex];

                    int weightIndex = truckIndex * 2;
                    int volumeIndex = weightIndex + 1;

                    int usedWeight = state.Usage[weightIndex];
                    int usedVolume = state.Usage[volumeIndex];

                    bool canFit =
                        product.Weight <= truck.MaxWeight - usedWeight &&
                        product.Volume <= truck.MaxVolume - usedVolume;

                    if (!canFit)
                        continue;

                    int[] newUsage = (int[])state.Usage.Clone();

                    newUsage[weightIndex] += product.Weight;
                    newUsage[volumeIndex] += product.Volume;

                    string newKey = CreateKey(newUsage);

                    decimal newValue =
                        state.TotalValue + product.Value;

                    // ---------------------------------------
                    // 5B. Merge Identical States
                    // ---------------------------------------

                    if (!nextDP.TryGetValue(
                            newKey,
                            out DPState? existingState) ||
                        newValue > existingState.TotalValue)
                    {
                        PathNode newPath = new PathNode
                        {
                            Parent = state.Path,
                            ProductID = product.ProductID,
                            TruckID = truck.TruckID
                        };

                        nextDP[newKey] = new DPState
                        {
                            Usage = newUsage,
                            TotalValue = newValue,
                            Path = newPath
                        };
                    }
                }

                // ---------------------------------------
                // 5C. Skip Optional Product
                // ---------------------------------------

                if (!product.IsMandatory)
                {
                    generatedTransitions++;

                    string existingKey = currentEntry.Key;

                    if (!nextDP.TryGetValue(
                            existingKey,
                            out DPState? existingState) ||
                        state.TotalValue > existingState.TotalValue)
                    {
                        nextDP[existingKey] = state;
                    }
                }
            }

            // ---------------------------------------
            // 6. Check Mandatory Allocation
            // ---------------------------------------

            if (nextDP.Count == 0)
            {
                return Failure(
                    "MandatoryAllocationImpossible",
                    $"Mandatory product {product.ProductID} cannot be allocated within available truck capacities."
                );
            }

            // ---------------------------------------
            // 7. Check State Limit
            // ---------------------------------------

            maxStatesInLayer = Math.Max(
                maxStatesInLayer,
                nextDP.Count
            );

            if (nextDP.Count > options.MaxStatesPerLayer)
            {
                return Failure(
                    "StateLimitReached",
                    "Maximum DP states limit reached. Optimal solution is not guaranteed."
                );
            }

            // ---------------------------------------
            // 8. Move to Next Layer
            // ---------------------------------------

            currentDP = nextDP;

            processedProducts++;
        }

        // ---------------------------------------
        // 9. Select Best Final State
        // ---------------------------------------

        DPState? bestState = null;

        decimal bestBalancedScore = -1;
        decimal bestAverageUtilization = -1;

        long totalMaxWeight = trucks.Sum(t => (long)t.MaxWeight);
        long totalMaxVolume = trucks.Sum(t => (long)t.MaxVolume);

        foreach (var entry in currentDP.OrderBy(
                     x => x.Key,
                     StringComparer.Ordinal))
        {
            DPState state = entry.Value;

            long usedWeight = 0;
            long usedVolume = 0;

            for (int i = 0; i < truckCount; i++)
            {
                usedWeight += state.Usage[i * 2];
                usedVolume += state.Usage[i * 2 + 1];
            }

            decimal weightUtilization =
                (decimal)usedWeight / totalMaxWeight * 100;

            decimal volumeUtilization =
                (decimal)usedVolume / totalMaxVolume * 100;

            decimal balancedScore =
                Math.Min(weightUtilization, volumeUtilization);

            decimal averageUtilization =
                (weightUtilization + volumeUtilization) / 2;

            bool isBetter =
                bestState == null ||
                state.TotalValue > bestState.TotalValue ||
                (
                    state.TotalValue == bestState.TotalValue &&
                    (
                        balancedScore > bestBalancedScore ||
                        (
                            balancedScore == bestBalancedScore &&
                            averageUtilization > bestAverageUtilization
                        )
                    )
                );

            if (isBetter)
            {
                bestState = state;

                bestBalancedScore = balancedScore;
                bestAverageUtilization = averageUtilization;
            }
        }

        if (bestState == null)
        {
            return Failure(
                "NoSolution",
                "No valid allocation was found."
            );
        }

        // ---------------------------------------
        // 10. Build Final Result
        // ---------------------------------------

        return BuildResult(
            bestState,
            products,
            trucks,
            processedProducts,
            generatedTransitions,
            maxStatesInLayer,
            currentDP.Count,
            stopwatch,
            result
        );
    }

    // ---------------------------------------
    // Create Unique State Key
    // ---------------------------------------

    private string CreateKey(int[] usage)
    {
        return string.Join(",", usage);
    }

    // ---------------------------------------
    // Reconstruct and Build Final Result
    // ---------------------------------------

    private OptimizationResult BuildResult(
        DPState bestState,
        List<Product> products,
        List<Truck> trucks,
        int processedProducts,
        long generatedTransitions,
        int maxStatesInLayer,
        int finalStateCount,
        Stopwatch stopwatch,
        OptimizationResult result)
    {
        // TruckID -> Product IDs
        Dictionary<int, List<int>> allocation = trucks.ToDictionary(
            t => t.TruckID,
            t => new List<int>()
        );

        // Follow parent pointers backwards
        PathNode? node = bestState.Path;

        while (node != null)
        {
            allocation[node.TruckID].Add(node.ProductID);

            node = node.Parent;
        }

        Dictionary<int, Product> productLookup =
            products.ToDictionary(p => p.ProductID);

        List<TruckResult> truckResults = new();

        long totalUsedWeight = 0;
        long totalUsedVolume = 0;

        long totalMaxWeight = 0;
        long totalMaxVolume = 0;

        foreach (Truck truck in trucks)
        {
            List<AllocatedProductResult> selectedProducts =
                allocation[truck.TruckID]
                    .Select(id => productLookup[id])
                    .OrderBy(p => p.ProductID)
                    .Select(p => new AllocatedProductResult
                    {
                        ProductID = p.ProductID,
                        ProductName = p.ProductName,
                        Value = p.Value,
                        Weight = p.Weight,
                        Volume = p.Volume,
                        IsMandatory = p.IsMandatory
                    })
                    .ToList();

            int usedWeight = selectedProducts.Sum(p => p.Weight);
            int usedVolume = selectedProducts.Sum(p => p.Volume);

            decimal truckValue =
                selectedProducts.Sum(p => p.Value);

            decimal weightUtilization =
                (decimal)usedWeight / truck.MaxWeight * 100;

            decimal volumeUtilization =
                (decimal)usedVolume / truck.MaxVolume * 100;

            totalUsedWeight += usedWeight;
            totalUsedVolume += usedVolume;

            totalMaxWeight += truck.MaxWeight;
            totalMaxVolume += truck.MaxVolume;

            truckResults.Add(new TruckResult
            {
                TruckID = truck.TruckID,
                TruckName = truck.TruckName,

                MaxWeight = truck.MaxWeight,
                MaxVolume = truck.MaxVolume,

                UsedWeight = usedWeight,
                UsedVolume = usedVolume,

                RemainingWeight = truck.MaxWeight - usedWeight,
                RemainingVolume = truck.MaxVolume - usedVolume,

                TotalValue = truckValue,

                WeightUtilizationPercent = weightUtilization,
                VolumeUtilizationPercent = volumeUtilization,

                Products = selectedProducts
            });
        }

        // ---------------------------------------
        // Fleet Utilization
        // ---------------------------------------

        decimal fleetWeightUtilization =
            (decimal)totalUsedWeight / totalMaxWeight * 100;

        decimal fleetVolumeUtilization =
            (decimal)totalUsedVolume / totalMaxVolume * 100;

        decimal balancedUtilization =
            Math.Min(
                fleetWeightUtilization,
                fleetVolumeUtilization
            );

        // ---------------------------------------
        // Unassigned Optional Products
        // ---------------------------------------

        HashSet<int> allocatedIds = allocation
            .SelectMany(x => x.Value)
            .ToHashSet();

        List<int> unassignedOptionalProducts = products
            .Where(p =>
                !p.IsMandatory &&
                !allocatedIds.Contains(p.ProductID))
            .Select(p => p.ProductID)
            .ToList();

        // ---------------------------------------
        // Populate SAME OptimizationResult Object
        // ---------------------------------------

        stopwatch.Stop();

        result.Success = true;
        result.IsOptimal = true;

        result.Status = "Optimal";
        result.Message = "Optimal allocation found.";

        result.TotalValue = bestState.TotalValue;

        result.WeightUtilizationPercent = fleetWeightUtilization;
        result.VolumeUtilizationPercent = fleetVolumeUtilization;
        result.BalancedUtilizationPercent = balancedUtilization;

        result.ExecutionMilliseconds = stopwatch.ElapsedMilliseconds;

        result.ProcessedProducts = processedProducts;
        result.GeneratedTransitions = generatedTransitions;
        result.MaxStatesInLayer = maxStatesInLayer;
        result.FinalStateCount = finalStateCount;

        result.Trucks = truckResults;

        result.UnassignedOptionalProductIds =
            unassignedOptionalProducts;

        return result;
    }
}