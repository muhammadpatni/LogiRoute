# LogiRoute 3-Tier Shipment Optimization API

## Overview
Complete shipment optimization system using 3 advanced algorithms:
1. **Container Optimization (Dynamic Programming)** - Allocate products to trucks
2. **Warehouse Optimization (Dynamic Programming)** - Distribute trucks to warehouses with company allocation
3. **Travel Optimization (Floyd-Warshall)** - Compute minimum-cost routes

---

## API Endpoint

### Complete Shipment Optimization
**POST** `/api/ShipmentOptimization/optimize-shipment`

---

## Request Body

```json
{
  "products": [
    {
      "productID": 1,
      "productName": "Product 001",
      "companyID": 7,
      "value": 637,
      "weight": 27,
      "volume": 8,
      "isMandatory": false
    },
    {
      "productID": 2,
      "productName": "Product 002",
      "companyID": 8,
      "value": 774,
      "weight": 44,
      "volume": 15,
      "isMandatory": true
    }
  ],
  "trucks": [
    {
      "truckID": 1,
      "truckName": "Cargo Container 01",
      "maxWeight": 1500,
      "maxVolume": 55
    },
    {
      "truckID": 2,
      "truckName": "Cargo Container 02",
      "maxWeight": 750,
      "maxVolume": 11
    }
  ],
  "warehouseIDs": [1, 2, 3],
  "options": {
    "maxStatesPerLayer": 120000,
    "maxExecutionMilliseconds": 60000
  }
}
```

### Request Fields

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `products` | Array | ? | List of products to optimize |
| `trucks` | Array | ? | List of available trucks/containers |
| `warehouseIDs` | Array | ? | Selected warehouses for distribution |
| `options` | Object | ? | Optimization parameters |

#### Product Object
| Field | Type | Required | Min | Max |
|-------|------|----------|-----|-----|
| `productID` | Integer | ? | 1 | - |
| `productName` | String | ? | - | - |
| `companyID` | Integer | ? | 1 | - |
| `value` | Decimal | ? | 0 | - |
| `weight` | Integer | ? | 0 | - |
| `volume` | Integer | ? | 0 | - |
| `isMandatory` | Boolean | ? | - | - |

#### Truck Object
| Field | Type | Required | Min |
|-------|------|----------|-----|
| `truckID` | Integer | ? | 1 |
| `truckName` | String | ? | - |
| `maxWeight` | Integer | ? | 1 |
| `maxVolume` | Integer | ? | 1 |

#### Options Object
| Field | Type | Default | Min | Max |
|-------|------|---------|-----|-----|
| `maxStatesPerLayer` | Integer | 120000 | 1 | 250000 |
| `maxExecutionMilliseconds` | Integer | 60000 | 1 | 300000 |

---

## Response Body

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
    "message": "Floyd-Warshall computed 3 warehouse nodes; 5 road links.",
    "executionMilliseconds": 89,
    "processedItems": 3,
    "generatedStates": 5
  },
  "productWarehouseAssignments": [
    {
      "productID": 1,
      "productName": "Product 001",
      "warehouseID": 1,
      "companyID": 7
    },
    {
      "productID": 2,
      "productName": "Product 002",
      "warehouseID": 2,
      "companyID": 8
    }
  ],
  "relocations": [
    {
      "productID": 41,
      "productName": "Product 041",
      "sourceWarehouseID": 1,
      "sourceWarehouseName": "Warehouse 1",
      "destinationWarehouseID": 2,
      "destinationWarehouseName": "Warehouse 2",
      "weight": 137,
      "volume": 43,
      "truckID": 20,
      "shortestPathCost": 45.5,
      "pathWarehouseIDs": [1, 5, 2]
    }
  ],
  "trucks": [
    {
      "truckID": 2,
      "truckName": "Cargo Container 02",
      "totalValue": 2096,
      "weightUtilization": 20.8,
      "volumeUtilization": 81.82,
      "productCount": 2,
      "targetWarehouses": [1, 2],
      "relocationCount": 1,
      "routeDistance": 95.5,
      "routeCost": 14325.00,
      "routeLegs": [
        {
          "stepNumber": 1,
          "fromWarehouseID": 1,
          "fromWarehouseName": "Warehouse 1",
          "toWarehouseID": 2,
          "toWarehouseName": "Warehouse 2",
          "distanceKM": 45.5,
          "legCost": 6825.00,
          "pathWarehouseIDs": [1, 5, 2],
          "actionType": "Delivery"
        },
        {
          "stepNumber": 2,
          "fromWarehouseID": 2,
          "fromWarehouseName": "Warehouse 2",
          "toWarehouseID": 3,
          "toWarehouseName": "Warehouse 3",
          "distanceKM": 50.0,
          "legCost": 7500.00,
          "pathWarehouseIDs": [2, 3],
          "actionType": "RelocationDropoff"
        }
      ]
    }
  ],
  "totalShipmentValue": 46963,
  "totalWeightUtilization": 11.39,
  "totalVolumeUtilization": 98.48,
  "totalDistanceKM": 285.5,
  "totalRouteCost": 42825.00,
  "totalRelocationCost": 6825.00,
  "unallocatedProductCount": 0
}
```

### Response Fields

#### Top Level
| Field | Type | Description |
|-------|------|-------------|
| `success` | Boolean | Overall optimization success |
| `message` | String | Status message |
| `shipmentID` | String | Unique identifier for this shipment |
| `containerOptimization` | TierResult | Tier 1 optimization results |
| `warehouseOptimization` | TierResult | Tier 2 optimization results |
| `travelOptimization` | TierResult | Tier 3 optimization results |
| `productWarehouseAssignments` | Array | Product-to-warehouse mappings |
| `relocations` | Array | Products requiring relocation |
| `trucks` | Array | Optimized truck routes |

#### TierResult Object
| Field | Type | Description |
|-------|------|-------------|
| `success` | Boolean | Tier optimization success |
| `status` | String | Tier status ("Optimal", "SubOptimal", "Failed") |
| `message` | String | Detailed status message |
| `executionMilliseconds` | Long | Execution time |
| `processedItems` | Long | Products/nodes processed |
| `generatedStates` | Long | States/transitions generated |

#### Truck Result
| Field | Type | Description |
|-------|------|-------------|
| `truckID` | Integer | Truck identifier |
| `truckName` | String | Truck name |
| `totalValue` | Decimal | Total value of products |
| `weightUtilization` | Decimal | Weight utilization % |
| `volumeUtilization` | Decimal | Volume utilization % |
| `productCount` | Integer | Number of products |
| `targetWarehouses` | Array | Warehouse delivery stops |
| `relocationCount` | Integer | Products to relocate |
| `routeDistance` | Double | Total route distance (KM) |
| `routeCost` | Decimal | Estimated route cost |
| `routeLegs` | Array | Detailed route legs |

---

## HTTP Status Codes

| Code | Meaning |
|------|---------|
| `200` | Optimization successful |
| `400` | Bad request (validation failed) |
| `500` | Server error (database/algorithm failure) |

---

## Error Responses

### Validation Error
```json
{
  "success": false,
  "message": "No selected warehouses provided",
  "tier": "Warehouse"
}
```

### Database Error
```json
{
  "success": false,
  "message": "Database error occurred",
  "error": "Cannot open server 'partex'..."
}
```

---

## Optimization Complexity

### Tier 1: Container Optimization
- **Algorithm**: Dynamic Programming
- **Time Complexity**: O(P × T × S_max)
- **Space Complexity**: O(S_max)
- **P**: Products, **T**: Trucks, **S_max**: Max states

### Tier 2: Warehouse Optimization  
- **Algorithm**: Dynamic Programming with Company Allocation
- **Time Complexity**: O(P × W × C × S_max)
- **Space Complexity**: O(W × C × S_max)
- **W**: Warehouses, **C**: Companies

### Tier 3: Travel Optimization
- **Algorithm**: Floyd-Warshall All-Pairs Shortest Path
- **Time Complexity**: O(V³)
- **Space Complexity**: O(V²)
- **V**: Warehouse vertices

---

## Example Usage

### cURL
```bash
curl -X POST http://localhost:5000/api/ShipmentOptimization/optimize-shipment \
  -H "Content-Type: application/json" \
  -d @shipment-request.json
```

### C# HttpClient
```csharp
using var client = new HttpClient();
var request = new ShipmentOptimizationRequest { /* ... */ };
var json = JsonSerializer.Serialize(request);
var content = new StringContent(json, Encoding.UTF8, "application/json");
var response = await client.PostAsync("http://localhost:5000/api/ShipmentOptimization/optimize-shipment", content);
var result = await response.Content.ReadAsAsync<ShipmentOptimizationResponse>();
```

### JavaScript/Fetch
```javascript
const response = await fetch('/api/ShipmentOptimization/optimize-shipment', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({
    products: [...],
    trucks: [...],
    warehouseIDs: [1, 2, 3]
  })
});
const result = await response.json();
```

---

## Notes

1. **Company Allocation**: Each warehouse has allocation limits per company. Products are distributed respecting these limits.
2. **Relocation**: When a warehouse can't accommodate a product due to capacity or company constraints, it's relocated to another warehouse via the minimum-cost route.
3. **Route Optimization**: Truck routes are optimized using Floyd-Warshall to visit all delivery warehouses and relocation points with minimum distance.
4. **Performance**: Optimization can be tuned via `maxStatesPerLayer` and `maxExecutionMilliseconds`.

---

## Author
LogiRoute Team - Advanced Shipment Optimization Engine
