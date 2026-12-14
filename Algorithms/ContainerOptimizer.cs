using System.Diagnostics;
using System.Globalization;
using LogiRoute.Models;

public class ContainerOptimizer
{
    // NOTE: Input validation is done once in DatasouceController.Optimize.
    //
    // Exact sparse DP. No beam / approximate pruning.
    // Only two EXACT prunings are used, both provably keep every optimal state:
    //   1. Bound pruning     : UpperBound(state) < best known feasible value  -> state can never win
    //   2. Dominance pruning : another state has strictly more value AND uses <= capacity in every truck
    // Result is always Optimal (or a clear failure if a safety limit is hit).

    private const decimal BoundEpsilon = 0.000001m;   // guards against decimal rounding in the fractional bound
    private const int DominanceChampions = 8;         // top states used as dominance checkers

    // ---------------------------------------
    // Internal DP Classes
    // ---------------------------------------

    private sealed class DPState
    {
        public int[] Usage = Array.Empty<int>();   // [W1, V1, W2, V2, ...]
        public long UsedWeight;                    // fleet total (sum of all Wt)
        public long UsedVolume;                    // fleet total (sum of all Vt)
        public decimal TotalValue;
        public PathNode? Path;
    }

    private sealed class PathNode
    {
        public PathNode? Parent;
        public int ProductID;
        public int TruckID;
    }

    private sealed class UsageComparer : IEqualityComparer<int[]>
    {
        public static readonly UsageComparer Instance = new();

        public bool Equals(int[]? x, int[]? y) =>
            ReferenceEquals(x, y) ||
            (x != null && y != null && x.AsSpan().SequenceEqual(y));

        public int GetHashCode(int[] usage)
        {
            var hash = new HashCode();
            foreach (int u in usage) hash.Add(u);
            return hash.ToHashCode();
        }
    }

    // Fractional knapsack over ONE dimension (weight or volume) for the remaining optional products.
    // Gives a value that no real completion can exceed.
    private sealed class FractionalKnapsack
    {
        private readonly long[] _cumSize;
        private readonly decimal[] _cumValue;
        private readonly int[] _size;
        private readonly decimal[] _value;

        public FractionalKnapsack(List<Product> items, Func<Product, int> sizeOf)
        {
            var sorted = items
                .OrderByDescending(p => sizeOf(p) == 0 ? double.PositiveInfinity : (double)p.Value / sizeOf(p))
                .ToList();

            int n = sorted.Count;
            _cumSize = new long[n + 1];
            _cumValue = new decimal[n + 1];
            _size = new int[n];
            _value = new decimal[n];

            for (int j = 0; j < n; j++)
            {
                _size[j] = sizeOf(sorted[j]);
                _value[j] = sorted[j].Value;
                _cumSize[j + 1] = _cumSize[j] + _size[j];
                _cumValue[j + 1] = _cumValue[j] + _value[j];
            }
        }

        public decimal MaxValue(long capacity)
        {
            // Largest prefix that fully fits (binary search on cumulative size)
            int lo = 0, hi = _cumSize.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (_cumSize[mid] <= capacity) lo = mid;
                else hi = mid - 1;
            }

            decimal result = _cumValue[lo];
            if (lo < _size.Length)
            {
                long rest = capacity - _cumSize[lo];
                if (rest > 0) result += _value[lo] * rest / _size[lo];
            }
            return result;
        }
    }

    // Everything about products[start..end] needed for the upper bound
    private sealed class LayerBound
    {
        public decimal MandatoryValue;
        public long MandatoryWeight;
        public long MandatoryVolume;
        public FractionalKnapsack ByWeight = null!;
        public FractionalKnapsack ByVolume = null!;
    }

    // ---------------------------------------
    // Main Optimization Function
    // ---------------------------------------

    public OptimizationResult Optimize(List<Product> products,List<Truck> trucks,OptimizationOptionsRequest? options = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        // Frontend ne options nahi bheje -> model ke defaults (practically no limit)
        options ??= new OptimizationOptionsRequest();

        OptimizationResult result = new OptimizationResult();

        // 1. Sort input (mandatory first, then by ID)
        products = products
            .OrderByDescending(p => p.IsMandatory) 
            .ThenBy(p => p.ProductID)
            .ToList();

        trucks = trucks
            .OrderBy(t => t.TruckID)
            .ToList();

        int productCount = products.Count;
        int truckCount = trucks.Count;
        int usageLength = truckCount * 2;

        result.TotalProducts = productCount;
        result.TotalTrucks = truckCount;

        // 2. Growth info for THIS problem (before DP)
        CalculateGrowth(products, trucks, result);

        int[] maxWeight = new int[truckCount]; 
        int[] maxVolume = new int[truckCount];
        int[] truckIds = new int[truckCount];
        for (int t = 0; t < truckCount; t++)
        {
            maxWeight[t] = trucks[t].MaxWeight;
            maxVolume[t] = trucks[t].MaxVolume;
            truckIds[t] = trucks[t].TruckID;
        }

        long fleetWeight = trucks.Sum(t => (long)t.MaxWeight);
        long fleetVolume = trucks.Sum(t => (long)t.MaxVolume);

        // Optional products by value (used by greedy lower bound)
        int[] optionalByValue = Enumerable.Range(0, productCount)
            .Where(i => !products[i].IsMandatory)
            .OrderByDescending(i => products[i].Value)
            .ThenBy(i => (long)products[i].Weight + products[i].Volume)
            .ToArray();

        // 3. Initial DP state
        int[] initialUsage = new int[usageLength];
        DPState initialState = new DPState { Usage = initialUsage };

        var currentDP = new Dictionary<int[], DPState>(UsageComparer.Instance)
        {
            [initialUsage] = initialState
        };

        bool hasLowerBound = false;
        decimal lowerBound = 0;   // value of best COMPLETE feasible solution found so far

        int[] scratch = new int[usageLength];
        int[] greedyWork = new int[usageLength];

        OptimizationResult Fail(string status, string message)
        {
            stopwatch.Stop();
            result.Success = false;
            result.IsOptimal = false;
            result.Status = status;
            result.Message = message;
            result.ExecutionMilliseconds = stopwatch.ElapsedMilliseconds;
            return result;
        }

        void TryImproveLowerBound(DPState state, int start)
        {
            decimal? value = GreedyCompletion(state.Usage, state.TotalValue, start,
                products, maxWeight, maxVolume, optionalByValue, greedyWork);

            if (value.HasValue && (!hasLowerBound || value.Value > lowerBound))
            {
                lowerBound = value.Value;
                hasLowerBound = true;
            }
        }

        TryImproveLowerBound(initialState, 0);

        // 4. Process products bottom-up
        for (int productIndex = 0; productIndex < productCount; productIndex++)
        {
            Product product = products[productIndex];
            int weight = product.Weight;
            int volume = product.Volume;
            bool isOptional = !product.IsMandatory;

            // Bound info for the products that remain AFTER this one
            LayerBound nextBound = BuildLayerBound(products, productIndex + 1);

            var nextDP = new Dictionary<int[], DPState>(currentDP.Count, UsageComparer.Instance);

            foreach (var (usage, state) in currentDP)
            {
                if (stopwatch.ElapsedMilliseconds >= options.MaxExecutionMilliseconds)
                {
                    return Fail(
                        "TimeLimitReached",
                        "Execution time limit reached before optimality could be proven.");
                }

                decimal newValue = state.TotalValue + product.Value;
                long childWeight = state.UsedWeight + weight;
                long childVolume = state.UsedVolume + volume;

                // Bound is the same for every truck (it uses fleet totals), so compute once
                bool childCannotWin = hasLowerBound &&
                    UpperBound(newValue, childWeight, childVolume, nextBound, fleetWeight, fleetVolume) < lowerBound;

                // 4A. Try assigning product to each truck
                for (int t = 0; t < truckCount; t++)
                {
                    int wi = t * 2;
                    int vi = wi + 1;

                    if (weight > maxWeight[t] - usage[wi] ||
                        volume > maxVolume[t] - usage[vi])
                        continue;

                    if (childCannotWin)
                        continue;

                    Array.Copy(usage, scratch, usageLength);
                    scratch[wi] += weight;
                    scratch[vi] += volume;

                    // 4B. Merge identical states (keep higher value, first one wins ties)
                    if (nextDP.TryGetValue(scratch, out DPState? existing))
                    {
                        if (newValue > existing.TotalValue)
                        {
                            nextDP[existing.Usage] = new DPState
                            {
                                Usage = existing.Usage,
                                UsedWeight = childWeight,
                                UsedVolume = childVolume,
                                TotalValue = newValue,
                                Path = new PathNode { Parent = state.Path, ProductID = product.ProductID, TruckID = truckIds[t] }
                            };
                        }
                    }
                    else
                    {
                        int[] newUsage = (int[])scratch.Clone();
                        nextDP.Add(newUsage, new DPState
                        {
                            Usage = newUsage,
                            UsedWeight = childWeight,
                            UsedVolume = childVolume,
                            TotalValue = newValue,
                            Path = new PathNode { Parent = state.Path, ProductID = product.ProductID, TruckID = truckIds[t] }
                        });
                    }
                }

                // 4C. Skip optional product
                if (isOptional)
                {
                    if (hasLowerBound &&
                        UpperBound(state.TotalValue, state.UsedWeight, state.UsedVolume, nextBound, fleetWeight, fleetVolume) < lowerBound)
                    {
                        // pruned by bound
                    }
                    else if (!nextDP.TryGetValue(usage, out DPState? existing) ||
                             state.TotalValue > existing.TotalValue)
                    {
                        nextDP[usage] = state;
                    }
                }
            }

            // 5. Mandatory allocation check
            if (nextDP.Count == 0)
            {
                return Fail(
                    "MandatoryAllocationImpossible",
                    $"Mandatory product {product.ProductID} cannot be allocated within available truck capacities.");
            }

            int nextStart = productIndex + 1;

            // 6. Improve lower bound from promising states (best value + least used)
            DPState? bestValueState = null;
            DPState? leastUsedState = null;
            double leastFill = double.MaxValue;

            foreach (DPState s in nextDP.Values)
            {
                if (bestValueState == null || s.TotalValue > bestValueState.TotalValue)
                    bestValueState = s;

                double fill = (double)s.UsedWeight / fleetWeight + (double)s.UsedVolume / fleetVolume;
                if (fill < leastFill)
                {
                    leastFill = fill;
                    leastUsedState = s;
                }
            }

            TryImproveLowerBound(bestValueState!, nextStart);
            if (!ReferenceEquals(leastUsedState, bestValueState))
                TryImproveLowerBound(leastUsedState!, nextStart);

            // 7. Exact bound pruning with the (possibly) improved lower bound
            var toRemove = new List<int[]>();

            if (hasLowerBound)
            {
                foreach (var (key, s) in nextDP)
                {
                    if (UpperBound(s.TotalValue, s.UsedWeight, s.UsedVolume, nextBound, fleetWeight, fleetVolume) < lowerBound)
                        toRemove.Add(key);
                }

                foreach (int[] key in toRemove) nextDP.Remove(key);
                toRemove.Clear();
            }

            // 8. Exact dominance pruning
            DPState[] champions = TopByValue(nextDP.Values, DominanceChampions);

            foreach (var (key, s) in nextDP)
            {
                foreach (DPState c in champions)
                {
                    if (c.TotalValue <= s.TotalValue) continue;
                    if (c.UsedWeight > s.UsedWeight || c.UsedVolume > s.UsedVolume) continue;

                    bool dominates = true;
                    for (int j = 0; j < usageLength; j++)
                    {
                        if (c.Usage[j] > key[j]) { dominates = false; break; }
                    }

                    if (dominates)
                    {
                        toRemove.Add(key);
                        break;
                    }
                }
            }

            foreach (int[] key in toRemove) nextDP.Remove(key);

            // 9. Safety limit (no approximation: fail clearly instead)
            if (nextDP.Count > options.MaxStatesPerLayer)
            {
                return Fail(
                    "StateLimitReached",
                    "State limit reached before optimality could be proven. Increase MaxStatesPerLayer.");
            }

            currentDP = nextDP;
        }

        // 10. Select best final state
        // max (value, balanced, average); exact tie -> smaller ordinal key wins
        DPState? bestState = null;
        int[]? bestKey = null;
        decimal bestBalancedScore = -1;
        decimal bestAverageUtilization = -1;

        foreach (var (usage, state) in currentDP)
        {
            decimal weightUtilization = (decimal)state.UsedWeight / fleetWeight * 100;
            decimal volumeUtilization = (decimal)state.UsedVolume / fleetVolume * 100;
            decimal balancedScore = Math.Min(weightUtilization, volumeUtilization);
            decimal averageUtilization = (weightUtilization + volumeUtilization) / 2;

            int cmp;
            if (bestState == null)
            {
                cmp = 1;
            }
            else
            {
                cmp = state.TotalValue.CompareTo(bestState.TotalValue);
                if (cmp == 0) cmp = balancedScore.CompareTo(bestBalancedScore);
                if (cmp == 0) cmp = averageUtilization.CompareTo(bestAverageUtilization);
                if (cmp == 0) cmp = string.CompareOrdinal(CreateKey(bestKey!), CreateKey(usage));
            }

            if (cmp > 0)
            {
                bestState = state;
                bestKey = usage;
                bestBalancedScore = balancedScore;
                bestAverageUtilization = averageUtilization;
            }
        }

        if (bestState == null)
            return Fail("NoSolution", "No valid allocation was found.");

        return BuildResult(bestState, products, trucks, stopwatch, result);
    }

    // ---------------------------------------
    // Upper bound: value so far + all remaining mandatory value
    //            + fractional knapsack of remaining optional items on fleet capacity.
    // Checked separately on weight and on volume; the smaller one is still a valid bound.
    // ---------------------------------------

    private static decimal UpperBound(
        decimal value, long usedWeight, long usedVolume,
        LayerBound bound, long fleetWeight, long fleetVolume)
    {
        long remainingWeight = fleetWeight - usedWeight - bound.MandatoryWeight;
        long remainingVolume = fleetVolume - usedVolume - bound.MandatoryVolume;

        // Remaining mandatory products cannot fit even in total -> no feasible completion
        if (remainingWeight < 0 || remainingVolume < 0)
            return decimal.MinValue;

        decimal optional = Math.Min(
            bound.ByWeight.MaxValue(remainingWeight),
            bound.ByVolume.MaxValue(remainingVolume));

        return value + bound.MandatoryValue + optional + BoundEpsilon;
    }

    private static LayerBound BuildLayerBound(List<Product> products, int start)
    {
        var bound = new LayerBound();
        var optional = new List<Product>();

        for (int i = start; i < products.Count; i++)
        {
            Product p = products[i];
            if (p.IsMandatory)
            {
                bound.MandatoryValue += p.Value;
                bound.MandatoryWeight += p.Weight;
                bound.MandatoryVolume += p.Volume;
            }
            else
            {
                optional.Add(p);
            }
        }

        bound.ByWeight = new FractionalKnapsack(optional, p => p.Weight);
        bound.ByVolume = new FractionalKnapsack(optional, p => p.Volume);
        return bound;
    }

    // ---------------------------------------
    // Lower bound: complete a state greedily into a REAL feasible solution.
    // Mandatory first (must all fit), then optional by value. Returns null if mandatory fails.
    // ---------------------------------------

    private static decimal? GreedyCompletion(
        int[] usage, decimal value, int start,
        List<Product> products, int[] maxWeight, int[] maxVolume,
        int[] optionalByValue, int[] work)
    {
        Array.Copy(usage, work, usage.Length);
        decimal total = value;

        for (int i = start; i < products.Count && products[i].IsMandatory; i++)
        {
            if (!TryPlace(products[i], work, maxWeight, maxVolume))
                return null;
            total += products[i].Value;
        }

        foreach (int idx in optionalByValue)
        {
            if (idx < start) continue;
            if (TryPlace(products[idx], work, maxWeight, maxVolume))
                total += products[idx].Value;
        }

        return total;
    }

    private static bool TryPlace(Product product, int[] work, int[] maxWeight, int[] maxVolume)
    {
        for (int t = 0; t < maxWeight.Length; t++)
        {
            int wi = t * 2;
            if (product.Weight <= maxWeight[t] - work[wi] &&
                product.Volume <= maxVolume[t] - work[wi + 1])
            {
                work[wi] += product.Weight;
                work[wi + 1] += product.Volume;
                return true;
            }
        }
        return false;
    }

    private static DPState[] TopByValue(IEnumerable<DPState> states, int count)
    {
        var top = new List<DPState>(count + 1);
        foreach (DPState s in states)
        {
            if (top.Count == count && s.TotalValue <= top[^1].TotalValue) continue;

            int pos = top.Count;
            while (pos > 0 && top[pos - 1].TotalValue < s.TotalValue) pos--;
            top.Insert(pos, s);
            if (top.Count > count) top.RemoveAt(top.Count - 1);
        }
        return top.ToArray();
    }

    private static string CreateKey(int[] usage) => string.Join(",", usage);

    // ---------------------------------------
    // Growth Function (4 outputs only)
    // ---------------------------------------
    //   P = products, T = trucks, M = mandatory, O = optional
    //   Mandatory product : T choices        (must go in exactly one truck)
    //   Optional product  : T + 1 choices    (one truck, or skip)
    //   Total assignments = T^M x (T+1)^O
    //   f(P,T) = Sum_{i=1..P} T^(m_i) x (T+1)^(o_i) x (T + o'_i)
    //   (mandatory products are processed first because of the sort in Optimize)

    private static double Log10Add(double a, double b)   // log10(10^a + 10^b)
    {
        if (double.IsNegativeInfinity(a)) return b;
        if (double.IsNegativeInfinity(b)) return a;
        double hi = Math.Max(a, b), lo = Math.Min(a, b);
        return hi + Math.Log10(1 + Math.Pow(10, lo - hi));
    }

    private static string FormatLog10(double log10)
    {
        if (double.IsNegativeInfinity(log10)) return "0";

        if (log10 < 6)
            return Math.Round(Math.Pow(10, log10)).ToString("N0", CultureInfo.InvariantCulture);

        int e = (int)Math.Floor(log10);
        double m = Math.Pow(10, log10 - e);
        return $"≈ {m.ToString("F2", CultureInfo.InvariantCulture)} × 10^{e}";
    }

    private static void CalculateGrowth(
        List<Product> products,
        List<Truck> trucks,
        OptimizationResult result)
    {
        // NOTE: products already sorted (mandatory first) in Optimize()
        int p = products.Count;
        int t = trucks.Count;
        int m = products.Count(x => x.IsMandatory);
        int o = p - m;

        double log10T = t > 0 ? Math.Log10(t) : 0;
        double log10T1 = Math.Log10(t + 1.0);

        double log10Transitions = double.NegativeInfinity;
        int mandDone = 0, optDone = 0;

        foreach (Product prod in products)
        {
            double log10Prev = mandDone * log10T + optDone * log10T1;   // T^m_i x (T+1)^o_i
            int branching = t + (prod.IsMandatory ? 0 : 1);             // T trucks (+1 skip if optional)
            if (branching > 0)
                log10Transitions = Log10Add(log10Transitions, log10Prev + Math.Log10(branching));

            if (prod.IsMandatory) mandDone++; else optDone++;
        }

        result.ProblemClassification =
            "Multiple 0/1 Knapsack (weight + volume) with mandatory items";

        // 1. Growth formula
        result.GrowthFormula =
            "f(P,T) = Σ_(i=1..P) T^(m_i) × (T+1)^(o_i) × (T + o'_i)\n" +
            "m_i, o_i = mandatory / optional products processed before product i; " +
            "o'_i = 1 if product i is optional, else 0";

        // 2. Growth calculation for this problem
        result.GrowthCalculation =
            $"P = {p}, T = {t}, Mandatory = {m}, Optional = {o}\n" +
            $"Total assignments = T^M × (T+1)^O = {t}^{m} × {t + 1}^{o} = {FormatLog10(m * log10T + o * log10T1)}\n" +
            $"f(P,T) = Σ ... = {FormatLog10(log10Transitions)} transitions (worst case)";

        // 3. Algorithm used
        result.AlgorithmUsed =
            "Exact Dynamic Programming over products (sparse capacity states) " +
            "with exact bound pruning and exact dominance pruning";

        // 4. Complexity class
        result.ComplexityClass =
            "NP-hard (strongly NP-hard). Multiple Knapsack generalizes Bin Packing. " +
            "The DP is pseudo-polynomial only for a fixed number of trucks.";
    }

    // ---------------------------------------
    // Reconstruct and Build Final Result
    // ---------------------------------------

    private OptimizationResult BuildResult(
        DPState bestState,
        List<Product> products,
        List<Truck> trucks,
        Stopwatch stopwatch,
        OptimizationResult result)
    {
        Dictionary<int, List<int>> allocation = trucks.ToDictionary(t => t.TruckID, _ => new List<int>());

        for (PathNode? node = bestState.Path; node != null; node = node.Parent)
            allocation[node.TruckID].Add(node.ProductID);

        Dictionary<int, Product> productLookup = products.ToDictionary(p => p.ProductID);

        List<TruckResult> truckResults = new(trucks.Count);

        long totalUsedWeight = 0, totalUsedVolume = 0;
        long totalMaxWeight = 0, totalMaxVolume = 0;

        foreach (Truck truck in trucks)
        {
            List<AllocatedProductResult> selectedProducts = allocation[truck.TruckID]
                .Select(id => productLookup[id])
                .OrderBy(p => p.ProductID)
                .Select(p => new AllocatedProductResult
                {
                    ProductID = p.ProductID,
                    ProductName = p.ProductName,
                    Value = p.Value,
                    Weight = p.Weight,
                    Volume = p.Volume,
                    IsMandatory = p.IsMandatory,
                    CompanyID = p.CompanyID
                })
                .ToList();

            int usedWeight = selectedProducts.Sum(p => p.Weight);
            int usedVolume = selectedProducts.Sum(p => p.Volume);
            decimal truckValue = selectedProducts.Sum(p => p.Value);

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
                WeightUtilizationPercent = (decimal)usedWeight / truck.MaxWeight * 100,
                VolumeUtilizationPercent = (decimal)usedVolume / truck.MaxVolume * 100,
                Products = selectedProducts
            });
        }

        decimal fleetWeightUtilization = (decimal)totalUsedWeight / totalMaxWeight * 100;
        decimal fleetVolumeUtilization = (decimal)totalUsedVolume / totalMaxVolume * 100;

        HashSet<int> allocatedIds = allocation.SelectMany(x => x.Value).ToHashSet();

        stopwatch.Stop();

        result.Success = true;
        result.IsOptimal = true;
        result.Status = "Optimal";
        result.Message = "Optimal allocation found (exact DP with bound + dominance pruning).";

        result.TotalValue = bestState.TotalValue;
        result.WeightUtilizationPercent = fleetWeightUtilization;
        result.VolumeUtilizationPercent = fleetVolumeUtilization;
        result.BalancedUtilizationPercent = Math.Min(fleetWeightUtilization, fleetVolumeUtilization);

        result.ExecutionMilliseconds = stopwatch.ElapsedMilliseconds;

        result.Trucks = truckResults;
        result.UnassignedOptionalProductIds = products
            .Where(p => !p.IsMandatory && !allocatedIds.Contains(p.ProductID))
            .Select(p => p.ProductID)
            .ToList();

        return result;
    }
}