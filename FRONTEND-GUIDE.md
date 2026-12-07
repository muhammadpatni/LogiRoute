# LogiRoute 3-Tier Shipment Optimization System - Complete Frontend Guide

## ?? System Overview

LogiRoute ek **enterprise-grade shipment optimization engine** ?? ?? ??? advanced algorithms ??????? ???? ??:

### ?? ??? ??? ???? ???

```
INPUT: Products + Trucks + Warehouses
           ?
      ??????????????????????????????????
      ? TIER 1: Container Optimization ?
      ? (Dynamic Programming)          ?
      ? ??? ?? products ?? truck ???   ?
      ??????????????????????????????????
           ?
      ??????????????????????????????????
      ? TIER 2: Warehouse Optimization ?
      ? (Dynamic Programming)          ?
      ? ??? ?? trucks ?? warehouse ??? ?
      ? + Company allocations          ?
      ??????????????????????????????????
           ?
      ??????????????????????????????????
      ? TIER 3: Travel Optimization    ?
      ? (Floyd-Warshall Algorithm)     ?
      ? Trucks ?? ??? ?? ???? ????     ?
      ? + ?? ?? ?? cost                ?
      ??????????????????????????????????
           ?
OUTPUT: Complete Shipment Plan
        ?? ??? ?? products ???? ???? ??
        ?? ??? ?? trucks ???? ???? ??
        ?? ????? ??? ?????
        ?? ?? leg ?? cost
        ?? ?? shipment cost
```

---

## ?? API Endpoint

### Single Endpoint ?? ?? ??? ???? ??:

```
POST /api/ShipmentOptimization/optimize-shipment
```

**Base URL**: `http://localhost:5000` (development)  
**Production**: `https://logiroute.example.com`

---

## ?? Input (Frontend ?? Backend ?? ??? ?????)

### Complete Request Structure

```json
{
  "products": [
    {
      "productID": 1,
      "productName": "Cement Bag 50kg",
      "companyID": 7,
      "value": 637,
      "weight": 50,
      "volume": 0.1,
      "isMandatory": false
    },
    {
      "productID": 2,
      "productName": "Steel Plate",
      "companyID": 8,
      "value": 2500,
      "weight": 100,
      "volume": 0.5,
      "isMandatory": true
    },
    {
      "productID": 3,
      "productName": "Wooden Door",
      "companyID": 7,
      "value": 1500,
      "weight": 80,
      "volume": 1.2,
      "isMandatory": false
    }
  ],

  "trucks": [
    {
      "truckID": 1,
      "truckName": "Truck A - 2 Ton",
      "maxWeight": 2000,
      "maxVolume": 10
    },
    {
      "truckID": 2,
      "truckName": "Truck B - 3 Ton",
      "maxWeight": 3000,
      "maxVolume": 15
    },
    {
      "truckID": 3,
      "truckName": "Truck C - 1 Ton",
      "maxWeight": 1000,
      "maxVolume": 8
    }
  ],

  "warehouseIDs": [1, 2, 3],

  "options": {
    "maxStatesPerLayer": 120000,
    "maxExecutionMilliseconds": 60000
  }
}
```

### ?? Input Details

#### ? Products Array
?? ????? ship ???? ???:

| Field | Type | Meaning | ???? |
|-------|------|---------|------|
| `productID` | Integer | Product ?? unique ID | 1, 2, 3 |
| `productName` | String | Product ?? ??? | "Cement Bag", "Steel Plate" |
| `companyID` | Integer | ??? ?? company ?? ?? | 7, 8, 9 |
| `value` | Decimal | Price/Value | 637.50, 2500.00 |
| `weight` | Integer | ??? (kg) | 50, 100, 80 |
| `volume` | Integer | ???/Volume (cubic meters) | 0.1, 0.5, 1.2 |
| `isMandatory` | Boolean | MUST ship ?? ?? optional | true, false |

**Important**:
- `isMandatory: true` = ?? product ??? ??? ???? ship ???? ?????
- `isMandatory: false` = ??? ??? ?? ?? ??????? ???? ?? unallocated ??? ??

#### ?? Trucks Array
?? vehicles ??????? ?? ???? ??:

| Field | Type | Meaning |
|-------|------|---------|
| `truckID` | Integer | Truck ?? unique ID |
| `truckName` | String | Truck ?? ??? (10 Ton ?????) |
| `maxWeight` | Integer | ????? ?? ????? weight ???? ?? ???? ?? (kg) |
| `maxVolume` | Integer | ????? ?? ????? volume (cubic meters) |

**Important**: 
- Truck ??? BOTH weight ??? volume ????? ?? limit ??
- ?? ???? full ?? ???? ?? ?? ????? ???? ??? ????
- ????: 2 Ton truck ??? 3000 kg weight ??? ???? ?? ???? 10 cubic meter ?? ????? ????

#### ?? Warehouse IDs
???? products distribute ???? ???:

```json
"warehouseIDs": [1, 2, 3]
```

?? warehouse ?? ???:
- Weight/Volume capacity
- Company-wise allocation limits (database ?? ??? ??)

**Example**: Warehouse 1 ??? Company 7 ?? ??? ??? 500kg weight allocate ??? ?? ?? ?? ????? Company 7 ?? products ???? ?? ?????

#### ?? Options (Advanced Tuning)

```json
"options": {
  "maxStatesPerLayer": 120000,          // DP states ?? limit
  "maxExecutionMilliseconds": 60000     // ???? ??? ??? calculate ????
}
```

- **maxStatesPerLayer**: ???? ???? ???? ????? accurate ???? slow
  - Default: 120,000
  - Min: 1
  - Max: 250,000

- **maxExecutionMilliseconds**: ???? milliseconds ??? ??? ???? ??
  - Default: 60,000 (60 seconds)
  - Min: 1
  - Max: 300,000 (5 minutes)

---

## ?? Output (Backend ?? Frontend ?? ??? ??? ??)

### Complete Response Structure

```json
{
  "success": true,
  "message": "Shipment fully optimized through all 3 tiers",
  "shipmentID": "25899cca-c9da-4e30-abf8-1d3d32e02e7c",

  "containerOptimization": {
    "success": true,
    "status": "Optimal",
    "message": "All products allocated to trucks",
    "executionMilliseconds": 1034,
    "processedItems": 16,
    "generatedStates": 873579
  },

  "warehouseOptimization": {
    "success": true,
    "status": "Optimal",
    "message": "All products allocated to warehouses",
    "executionMilliseconds": 245,
    "processedItems": 16,
    "generatedStates": 42018
  },

  "travelOptimization": {
    "success": true,
    "status": "RoutesOptimized",
    "message": "Floyd-Warshall computed 3 warehouse nodes",
    "executionMilliseconds": 89,
    "processedItems": 3,
    "generatedStates": 5
  },

  "productWarehouseAssignments": [
    {
      "productID": 1,
      "productName": "Cement Bag 50kg",
      "warehouseID": 1,
      "companyID": 7
    },
    {
      "productID": 2,
      "productName": "Steel Plate",
      "warehouseID": 2,
      "companyID": 8
    },
    {
      "productID": 3,
      "productName": "Wooden Door",
      "warehouseID": 1,
      "companyID": 7
    }
  ],

  "relocations": [
    {
      "productID": 41,
      "productName": "Product 041",
      "sourceWarehouseID": 1,
      "sourceWarehouseName": "Warehouse A",
      "destinationWarehouseID": 2,
      "destinationWarehouseName": "Warehouse B",
      "weight": 137,
      "volume": 43,
      "truckID": 20,
      "shortestPathCost": 45.5,
      "pathWarehouseIDs": [1, 5, 2]
    }
  ],

  "trucks": [
    {
      "truckID": 1,
      "truckName": "Truck A - 2 Ton",
      "totalValue": 2096,
      "weightUtilization": 42.3,
      "volumeUtilization": 85.5,
      "productCount": 2,
      "targetWarehouses": [1, 2],
      "relocationCount": 1,
      "routeDistance": 95.5,
      "routeCost": 14325.00,
      "routeLegs": [
        {
          "stepNumber": 1,
          "fromWarehouseID": 1,
          "fromWarehouseName": "Warehouse A",
          "toWarehouseID": 2,
          "toWarehouseName": "Warehouse B",
          "distanceKM": 45.5,
          "legCost": 6825.00,
          "pathWarehouseIDs": [1, 5, 2],
          "actionType": "Delivery"
        },
        {
          "stepNumber": 2,
          "fromWarehouseID": 2,
          "fromWarehouseName": "Warehouse B",
          "toWarehouseID": 3,
          "toWarehouseName": "Warehouse C",
          "distanceKM": 50.0,
          "legCost": 7500.00,
          "pathWarehouseIDs": [2, 3],
          "actionType": "RelocationDropoff"
        }
      ]
    },
    {
      "truckID": 2,
      "truckName": "Truck B - 3 Ton",
      "totalValue": 5420,
      "weightUtilization": 65.2,
      "volumeUtilization": 72.1,
      "productCount": 3,
      "targetWarehouses": [1, 3],
      "relocationCount": 0,
      "routeDistance": 120.3,
      "routeCost": 18045.00,
      "routeLegs": [
        {
          "stepNumber": 1,
          "fromWarehouseID": 1,
          "fromWarehouseName": "Warehouse A",
          "toWarehouseID": 3,
          "toWarehouseName": "Warehouse C",
          "distanceKM": 120.3,
          "legCost": 18045.00,
          "pathWarehouseIDs": [1, 5, 7, 3],
          "actionType": "Delivery"
        }
      ]
    }
  ],

  "totalShipmentValue": 46963,
  "totalWeightUtilization": 54.3,
  "totalVolumeUtilization": 78.8,
  "totalDistanceKM": 215.8,
  "totalRouteCost": 32370.00,
  "totalRelocationCost": 6825.00,
  "unallocatedProductCount": 0
}
```

### ?? Output Explanation

#### Success & Status
```json
{
  "success": true,                    // ?? ??? ???? ??
  "message": "Shipment fully...",     // ?????
  "shipmentID": "25899cca-..."        // ?? shipment ?? unique ID
}
```

#### 3 Tiers ?? Results

**TIER 1: Container Optimization**
```json
"containerOptimization": {
  "success": true,              // ??? products trucks ??? fit ?? ???
  "status": "Optimal",          // Optimal ?? SubOptimal
  "message": "All products allocated to trucks",
  "executionMilliseconds": 1034,// ???? ??? ???
  "processedItems": 16,         // ???? products process ?????
  "generatedStates": 873579     // ???? DP states ??? (calculation complexity)
}
```

**TIER 2: Warehouse Optimization**
```json
"warehouseOptimization": {
  "success": true,              // ??? trucks warehouses ??? fit ?? ??
  "status": "Optimal",
  "message": "All products allocated to warehouses",
  "executionMilliseconds": 245,
  "processedItems": 16,
  "generatedStates": 42018
}
```

**TIER 3: Travel Optimization**
```json
"travelOptimization": {
  "success": true,              // ??? routes ?? ???
  "status": "RoutesOptimized",
  "message": "Floyd-Warshall computed...",
  "executionMilliseconds": 89,
  "processedItems": 3,          // 3 warehouses
  "generatedStates": 5          // 5 roads/edges
}
```

#### Product Assignments
```json
"productWarehouseAssignments": [
  {
    "productID": 1,                 // ??? ?? product
    "productName": "Cement Bag",
    "warehouseID": 1,               // ?? warehouse ??? ???? ??
    "companyID": 7                  // ??? ?? company ?? ??
  }
]
```

**Meaning**: Product 1 warehouse 1 ??? ???? ??

#### Relocations
```json
"relocations": [
  {
    "productID": 41,                           // ??? ?? product
    "productName": "Product 041",
    "sourceWarehouseID": 1,                    // ???? ??
    "sourceWarehouseName": "Warehouse A",
    "destinationWarehouseID": 2,               // ???? ???? ??
    "destinationWarehouseName": "Warehouse B",
    "weight": 137,                             // ???
    "volume": 43,
    "truckID": 20,                             // ??? ?? truck relocation ??? ??
    "shortestPathCost": 45.5,                  // Cost of relocation
    "pathWarehouseIDs": [1, 5, 2]             // ?????: 1 ? 5 ? 2
  }
]
```

**Meaning**: Product 41 warehouse 1 ?? warehouse 2 ?? move ???? ?? (Truck 20 ??????? ???? ????)

#### Truck Routes
```json
"trucks": [
  {
    "truckID": 1,                              // Truck ?? ID
    "truckName": "Truck A",
    "totalValue": 2096,                        // ?? value ?? ?? ???? ??
    "weightUtilization": 42.3,                 // ??? ?? ???? ???? ???????
    "volumeUtilization": 85.5,                 // volume ?? ???? ???? ???????
    "productCount": 2,                         // ???? products
    "targetWarehouses": [1, 2],                // ???? ???? ?? (delivery points)
    "relocationCount": 1,                      // ???? products relocate ???? ???
    "routeDistance": 95.5,                     // ?? ????? (km)
    "routeCost": 14325.00,                     // ?? travel cost (45.5 km × 150 Rs/km = 6825)
    "routeLegs": [
      {
        "stepNumber": 1,                       // ???? step
        "fromWarehouseID": 1,                  // ???? ?? ????
        "fromWarehouseName": "Warehouse A",
        "toWarehouseID": 2,                    // ???? ????
        "toWarehouseName": "Warehouse B",
        "distanceKM": 45.5,                    // ?????
        "legCost": 6825.00,                    // ?? leg ?? cost (45.5 × 150)
        "pathWarehouseIDs": [1, 5, 2],        // ?????: Warehouse 1 ? 5 ? 2
        "actionType": "Delivery"               // ??? ??? ?? (Delivery/Relocation)
      }
    ]
  }
]
```

#### Summary Statistics
```json
"totalShipmentValue": 46963,              // ?? value
"totalWeightUtilization": 54.3,           // ?????? ??? ???? ??????? ???
"totalVolumeUtilization": 78.8,           // ?????? volume ???? ??????? ???
"totalDistanceKM": 215.8,                 // ???? trucks ?? ?? ?????
"totalRouteCost": 32370.00,               // ???? trucks ?? travel cost
"totalRelocationCost": 6825.00,           // ???? relocations ?? cost
"unallocatedProductCount": 0              // ???? products ???? ?? ????
```

---

## ?? Frontend Implementation Guide

### Step 1: Input Form ?????

```html
<form id="shipmentForm">
  <!-- Products Section -->
  <div class="products-section">
    <h3>Products</h3>
    <table id="productsTable">
      <thead>
        <tr>
          <th>Product ID</th>
          <th>Name</th>
          <th>Company ID</th>
          <th>Value</th>
          <th>Weight (kg)</th>
          <th>Volume (m³)</th>
          <th>Mandatory</th>
        </tr>
      </thead>
      <tbody id="productsBody"></tbody>
    </table>
    <button type="button" onclick="addProductRow()">+ Add Product</button>
  </div>

  <!-- Trucks Section -->
  <div class="trucks-section">
    <h3>Trucks</h3>
    <table id="trucksTable">
      <thead>
        <tr>
          <th>Truck ID</th>
          <th>Name</th>
          <th>Max Weight (kg)</th>
          <th>Max Volume (m³)</th>
        </tr>
      </thead>
      <tbody id="trucksBody"></tbody>
    </table>
    <button type="button" onclick="addTruckRow()">+ Add Truck</button>
  </div>

  <!-- Warehouses Section -->
  <div class="warehouses-section">
    <h3>Select Warehouses</h3>
    <div id="warehouseCheckboxes"></div>
  </div>

  <!-- Options Section -->
  <div class="options-section">
    <label>Max States Per Layer: <input type="number" id="maxStates" value="120000"></label>
    <label>Max Execution Time (ms): <input type="number" id="maxTime" value="60000"></label>
  </div>

  <button type="submit">Optimize Shipment</button>
</form>
```

### Step 2: JavaScript - Request ??????

```javascript
document.getElementById('shipmentForm').addEventListener('submit', async (e) => {
  e.preventDefault();

  // Input collect ????
  const products = collectProducts();
  const trucks = collectTrucks();
  const warehouseIDs = collectSelectedWarehouses();

  const request = {
    products: products,
    trucks: trucks,
    warehouseIDs: warehouseIDs,
    options: {
      maxStatesPerLayer: parseInt(document.getElementById('maxStates').value),
      maxExecutionMilliseconds: parseInt(document.getElementById('maxTime').value)
    }
  };

  console.log('Sending request:', request);

  try {
    const response = await fetch('http://localhost:5000/api/ShipmentOptimization/optimize-shipment', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json'
      },
      body: JSON.stringify(request)
    });

    if (!response.ok) {
      throw new Error(`HTTP error! status: ${response.status}`);
    }

    const result = await response.json();
    console.log('Response:', result);

    if (result.success) {
      displayResults(result);
    } else {
      alert('Optimization failed: ' + result.message);
    }
  } catch (error) {
    console.error('Error:', error);
    alert('Error calling optimization API');
  }
});
```

### Step 3: Display Results

```javascript
function displayResults(result) {
  // Tier Results
  console.log('=== TIER 1: Container Optimization ===');
  console.log(result.containerOptimization);

  console.log('=== TIER 2: Warehouse Optimization ===');
  console.log(result.warehouseOptimization);

  console.log('=== TIER 3: Travel Optimization ===');
  console.log(result.travelOptimization);

  // Product Assignments
  console.log('=== Product Assignments ===');
  result.productWarehouseAssignments.forEach(a => {
    console.log(`Product ${a.productID} ? Warehouse ${a.warehouseID}`);
  });

  // Relocations
  if (result.relocations.length > 0) {
    console.log('=== Relocations ===');
    result.relocations.forEach(r => {
      console.log(`Product ${r.productID}: ${r.sourceWarehouseID} ? ${r.destinationWarehouseID} (Cost: ${r.shortestPathCost})`);
    });
  }

  // Truck Routes
  console.log('=== Truck Routes ===');
  result.trucks.forEach(truck => {
    console.log(`Truck ${truck.truckID}: ${truck.routeLegs.length} legs, Distance: ${truck.routeDistance}km, Cost: ${truck.routeCost}`);
    truck.routeLegs.forEach(leg => {
      console.log(`  ? ${leg.fromWarehouseName} to ${leg.toWarehouseName} (${leg.distanceKM}km)`);
    });
  });

  // Summary
  console.log('=== Summary ===');
  console.log(`Total Cost: ${result.totalRouteCost + result.totalRelocationCost}`);
  console.log(`Total Distance: ${result.totalDistanceKM}km`);
  console.log(`Unallocated: ${result.unallocatedProductCount} products`);
}
```

---

## ?? Data Flow (Frontend ? Backend)

```
????????????????????
?   FRONTEND       ?
?   (React/Vue)    ?
????????????????????
         ?
         ? POST /api/ShipmentOptimization/optimize-shipment
         ? {products[], trucks[], warehouseIDs[]}
         ?
????????????????????????????????????
?   BACKEND API CONTROLLER         ?
?   ShipmentOptimizationController ?
????????????????????????????????????
         ?
         ??? Validate Input
         ?
         ??? Load from Database:
         ?   - All products master
         ?   - Company allocations
         ?   - Warehouse data
         ?   - Road network
         ?
         ???????????????????????????????????
         ?  TIER 1: Container Optimizer    ?
         ?  Products ? Trucks (DP)         ?
         ???????????????????????????????????
         ?  TIER 2: Warehouse Optimizer    ?
         ?  Trucks ? Warehouses (DP)       ?
         ?  + Relocations                  ?
         ???????????????????????????????????
         ?  TIER 3: Route Optimizer        ?
         ?  Warehouses ? Routes (F-W)      ?
         ???????????????????????????????????
         ?
         ?
????????????????????????????????????
?   RESPONSE JSON                  ?
?   - Tier Results                 ?
?   - Assignments                  ?
?   - Routes & Costs               ?
?   - Summary Stats                ?
?????????????????????????????????????
         ?
         ?
????????????????????????????????????
?   FRONTEND                       ?
?   Display & Visualization        ?
?   - Show Truck Routes on Map     ?
?   - Product Assignments Table    ?
?   - Cost Breakdown               ?
?   - Export to PDF/Excel          ?
????????????????????????????????????
```

---

## ?? Display Recommendations

### 1. Summary Dashboard
```
??????????????????????????????????????
?  SHIPMENT OPTIMIZATION RESULTS      ?
??????????????????????????????????????
? Shipment ID: 25899cca-c9da-...     ?
? Total Cost: Rs 32,370              ?
? Total Distance: 215.8 km           ?
? Trucks Used: 2                     ?
? Products Allocated: 16/16          ?
? Avg Weight Utilization: 54.3%      ?
? Avg Volume Utilization: 78.8%      ?
??????????????????????????????????????
```

### 2. Truck Routes Table
```
??????????????????????????????????????????????????????????????
? Truck      ? Products ? Warehouses ? Distance ? Cost       ?
??????????????????????????????????????????????????????????????
? Truck A    ? 2        ? 1, 2       ? 95.5 km  ? Rs 14,325  ?
? Truck B    ? 3        ? 1, 3       ? 120.3 km ? Rs 18,045  ?
? Truck C    ? 1        ? 2          ? 50.0 km  ? Rs 7,500   ?
??????????????????????????????????????????????????????????????
```

### 3. Route Legs Breakdown
```
Truck A Route:
?? Leg 1: Warehouse A ? Warehouse B (45.5 km, Rs 6,825)
?  Path: A ? Warehouse5 ? B
?  Action: Delivery
?? Leg 2: Warehouse B ? Warehouse C (50.0 km, Rs 7,500)
?  Path: B ? C
?  Action: Relocation Dropoff
?? Total: 95.5 km, Rs 14,325
```

### 4. Product Allocation Map
```
Product Assignments:
?? Product 1 (Cement) ? Warehouse 1 ?
?? Product 2 (Steel) ? Warehouse 2 ?
?? Product 3 (Wood) ? Warehouse 1 ?
?? ...

Relocations:
?? Product 41 ? Warehouse 1 ? Warehouse 2 (45.5 cost)
```

---

## ?? Error Handling

### Common Error Responses

**1. Validation Failed**
```json
{
  "success": false,
  "message": "No selected warehouses provided",
  "tier": "Warehouse"
}
```

**2. Database Error**
```json
{
  "success": false,
  "message": "Database error occurred",
  "error": "Cannot connect to server"
}
```

**3. Optimization Failed (Mandatory Product Can't Fit)**
```json
{
  "success": false,
  "message": "Product X cannot be allocated. Company allocation or remaining warehouse capacity is insufficient",
  "tier": "Warehouse"
}
```

**4. Route Not Found**
```json
{
  "success": false,
  "message": "No road-graph path is available for truck 1 route",
  "tier": "Routing"
}
```

---

## ?? Frontend Checklist

### Input Validation
- [ ] ?? products ????? ???
- [ ] ?? trucks ????? ???
- [ ] ?? ?? ?? ??? warehouse selected ??
- [ ] Product IDs unique ???
- [ ] Truck IDs unique ???
- [ ] Weight ??? volume values positive ???

### Display
- [ ] Success message ????
- [ ] Tier-wise results ?????
- [ ] Product assignments table ??? ?????
- [ ] Truck routes ?????
- [ ] Cost breakdown ?????
- [ ] Relocations highlight ????

### User Experience
- [ ] Loading spinner ??????? ?? API call ??
- [ ] Error messages ???? ???
- [ ] Shipment ID copy ???? ?? ??? ??
- [ ] Export to PDF option ??
- [ ] Print option ??

---

## ?? Key Points for Frontend Dev

1. **API ????? JSON ???? ??** - `Content-Type: application/json` ????? ??
2. **?ipmentID unique ??** - ?? optimization ?? track ???? ?? ??? save ????
3. **Relocations optional ???** - ??? 0 ??? ?? normal ??
4. **Routes optimization ?? ??? ???** - incomplete routes error ??
5. **Costs ????? positive** - negative cost invalid ??

---

## ?? Integration Example (React)

```javascript
import React, { useState } from 'react';
import axios from 'axios';

function ShipmentOptimizer() {
  const [loading, setLoading] = useState(false);
  const [results, setResults] = useState(null);
  const [error, setError] = useState(null);
  const [formData, setFormData] = useState({
    products: [],
    trucks: [],
    warehouseIDs: [],
    options: { maxStatesPerLayer: 120000, maxExecutionMilliseconds: 60000 }
  });

  const handleOptimize = async () => {
    setLoading(true);
    setError(null);
    try {
      const response = await axios.post(
        'http://localhost:5000/api/ShipmentOptimization/optimize-shipment',
        formData
      );

      if (response.data.success) {
        setResults(response.data);
      } else {
        setError(response.data.message);
      }
    } catch (err) {
      setError(err.message);
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="optimizer">
      {/* Input Form */}
      <div className="input-section">
        {/* Form fields here */}
        <button onClick={handleOptimize} disabled={loading}>
          {loading ? 'Optimizing...' : 'Optimize Shipment'}
        </button>
      </div>

      {/* Results */}
      {error && <div className="error">{error}</div>}

      {results && (
        <div className="results">
          <h2>Results for {results.shipmentID}</h2>

          <div className="summary">
            <p>Total Cost: Rs {results.totalRouteCost + results.totalRelocationCost}</p>
            <p>Total Distance: {results.totalDistanceKM} km</p>
            <p>Trucks Used: {results.trucks.length}</p>
          </div>

          <div className="trucks">
            {results.trucks.map(truck => (
              <div key={truck.truckID} className="truck-card">
                <h4>{truck.truckName}</h4>
                <p>Route: {truck.routeDistance} km</p>
                <p>Cost: Rs {truck.routeCost}</p>
                <ul>
                  {truck.routeLegs.map((leg, idx) => (
                    <li key={idx}>
                      {leg.fromWarehouseName} ? {leg.toWarehouseName}
                      ({leg.distanceKM} km, Rs {leg.legCost})
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

export default ShipmentOptimizer;
```

---

## ? Ready to Build!

?? ?? ?? ??? complete information ??:
- ? ??? input ???? ??
- ? ??? output ??? ??
- ? ???? display ???? ??
- ? Error handling ???? ????
- ? Integration ?? ????

**Happy Frontend Coding!** ??
