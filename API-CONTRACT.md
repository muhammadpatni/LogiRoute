# LogiRoute API contract

The API uses the existing `Datasouce` route spelling. JSON request property names are case-insensitive, so the frontend may send camelCase. Responses use PascalCase property names. Send each endpoint's complete prior response as the next endpoint's request body; do not reconstruct or omit fields from the result.

## Pipeline

1. `POST /Datasouce/Optimize` — validate the shipment and run the existing container DP.
2. `POST /Datasouce/Warehouse` — accept the successful Optimize response, load master/inventory/road data, allocate products, plan relocations, and calculate routes.
3. `POST /Datasouce/Commit` — accept the successful Warehouse response and atomically apply its allocations and relocations. This endpoint does not recalculate routing.

A successful result carries the same `ShipmentID` through the pipeline. Retain it unchanged for commit idempotency.

## 1. Container optimization

Request (`Options` is optional, as in the current frontend):

```json
{
  "products": [
	{ "productID": 10, "productName": "Item A", "companyID": 4, "weight": 12, "volume": 8, "value": 50.0, "isMandatory": true }
  ],
  "trucks": [
	{ "truckID": 2, "truckName": "Container 2", "maxWeight": 100, "maxVolume": 80 }
  ],
  "warehouses": [
	{ "warehouseID": 3, "warehouseName": "North", "maxWeight": 500, "maxVolume": 400 }
  ],
  "options": { "maxStatesPerLayer": 120000, "maxExecutionMilliseconds": 60000 }
}
```

Product/truck/warehouse identifiers must be unique and positive. Product weight, volume and value cannot be negative; capacities must be positive. Options, when supplied, allow `MaxStatesPerLayer` from 1 through 250000 and `MaxExecutionMilliseconds` from 1 through 60000. A successful response includes `Success`, `Status`, `Message`, `ShipmentID`, `Trucks`, selected `Warehouses`, totals/utilization and measured DP analysis fields (`GeneratedTransitions`, `MaxStatesInLayer`, `FinalStateCount`). Mandatory products that cannot fit fail with HTTP 400; optional products that do not fit are reported in `UnassignedOptionalProductIds`.

Response excerpt:

```json
{
  "Success": true,
  "Status": "Optimal",
  "Message": "Optimal allocation found.",
  "ShipmentID": "<guid>",
  "Trucks": [
	{ "TruckID": 2, "UsedWeight": 12, "UsedVolume": 8, "RemainingWeight": 88, "RemainingVolume": 72, "Products": [{ "ProductID": 10, "CompanyID": 4, "Weight": 12, "Volume": 8, "IsMandatory": true }] }
  ],
  "Warehouses": [{ "WarehouseID": 3, "WarehouseName": "North", "MaxWeight": 500, "MaxVolume": 400 }],
  "TotalValue": 50.0,
  "UnassignedOptionalProductIds": []
}
```

## 2. Warehouse allocation, relocation and routing

Request: the complete successful `/Optimize` response. The endpoint validates selected truck/warehouse capacities and incoming product metadata against database masters. New incoming products prefer the selected warehouses (relocating existing inventory out when needed to free space). If a selected warehouse has no company quota or insufficient remaining capacity for a product even after relocation, the product may be routed/relocated to another reachable database warehouse that satisfies company quota, total capacity, and shortest-path constraints. Existing inventory and company allocations are loaded across all warehouses for relocation planning; relocation may use any database warehouse that satisfies company quota, total capacity, truck remaining capacity and shortest-path constraints. It allocates all loaded products or returns HTTP 400; it does not report partial allocation as success.

Successful response adds or updates:

- `WarehouseAllocations` and `ProductWarehouseMap` (preferring selected warehouses, with eligible database warehouses as fallback/relocation targets).
- `UnallocatedProductIds` and `UnallocatedProductReasons` (empty on success).
- `Relocations`, with `ProductID`, `ProductName`, `CompanyID`, `Weight`, `Volume`, `Value`, `Quantity`, `SourceWarehouseID`, `DestinationWarehouseID`, `PossibleDestinationWarehouseIDs`, `TruckID`, `ShortestPathCost` and `PathWarehouseIDs`.
- `WarehouseAnalysis`, including before/after/remaining weight and volume, product counts, utilization and DP state/timing metrics.
- `RoutingAnalysis`, `ShortestDistances`, `Warehouses`, and truck route fields: `TargetWarehouseIDs`, `TruckRelocations`, `ShortestRouteWarehouseIDs`, `ShortestRouteDistance`, `EstimatedRouteCost` and `RouteLegs`.

`ShortestDistances` maps keys such as `3->9` to finite distances in kilometres; unreachable pairs are omitted. `PathWarehouseIDs` includes intermediate nodes. Route legs expose `FromWarehouseID`, `ToWarehouseID`, `DistanceKM`, `LegCost` and `PathWarehouseIDs`. `ShortestRouteDistance`, `DistanceKM` and the historically named relocation `ShortestPathCost` are distances in kilometres. `LegCost` and `EstimatedRouteCost` use the current fixed rate of 150 cost units per kilometre; no currency is configured. Weight and volume values use the same units as the database capacities, without conversion. Relocation candidates include only destinations legal under current total capacity, company quota, reachable-route and at-least-one-unit truck-capacity constraints; the chosen destination is deterministic. A truck's remaining weight and volume are consumed cumulatively across its relocations.

## 3. Commit

Request: the complete successful `/Datasouce/Warehouse` response. On success, the response retains the result and sets `IsCommitted: true`, `Status: "Committed"`, and `RoutingAnalysis.IsCommitted: true`. Repeating a commit with the same `ShipmentID` does not apply inventory changes again.

Commit updates `WarehouseProducts` in one SQL transaction: relocation quantity is subtracted at source and added at destination; a new allocation adds one unit. A failed operation is rolled back. Invalid request/state returns HTTP 400 or 409; database failures return a generic HTTP 500 response without connection/query details.

## Common failure fields

Validation and planning failures return HTTP 400 with `Success: false`, a stable `Status`, a displayable `Message`, and, for allocation failures, `UnallocatedProductIds` plus `UnallocatedProductReasons`. Commit conflicts return HTTP 409. Database errors are logged server-side and do not expose credentials or SQL text.

## Database mapping and deployment assumptions

The service reads the existing tables `Products`, `Containers`, `Warehouses`, `WarehouseProducts`, `WarehouseCompanyAllocation`, and `WarehouseRoads`. Mappings currently used are:

- `Products`: `ProductID`, `CompanyID`, `ProductName`, `Price` (API `Value`), `Weight`, `Volume`; `IsMandatory` is read when present.
- `Containers`: `ContainerID` (or `TruckID`), `ContainerName`/`ContainerType`/`Name`, `MaxWeight`, `MaxVolume`.
- `Warehouses`: `WarehouseID`, `WarehouseName`, `MaxWeight`, `MaxVolume`.
- `WarehouseProducts`: `WarehouseID`, `ProductID`, `CompanyID`, `Quantity`.
- `WarehouseCompanyAllocation`: `WarehouseID`, `CompanyID`, `AllocatedWeight`, `AllocatedVolume` (mapped to API model `WeightAllocation`, `VolumeAllocation`). A missing quota does not permit that company's product to be allocated there.
- `WarehouseRoads`: `RoadID` (preserved as text so identifiers such as `RD001` are supported), `FromWarehouseID`, `ToWarehouseID`, `DistanceKM`; optional `IsOneWay` or `OneWay` is honored. Without a one-way column, roads are treated as two-way.

`appsettings.json` contains the non-secret `ConnectionStrings:DefaultConnection` server/database settings. SQL credentials must be stored outside source control as `SqlServer:UserId` and `SqlServer:Password` in .NET User Secrets or as environment configuration. The commit service creates `[dbo].[LogiRouteCommit]` on first commit and uses its unique `ShipmentID` key plus a transaction-scoped SQL application lock. The database identity therefore needs permission to create that table on first use, or an administrator should provision the same table and primary key ahead of time. The `[dbo]` schema and ledger name are implementation assumptions. Confirm these mappings, column types, and permissions against the deployment database before enabling commits.
