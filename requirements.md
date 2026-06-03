# UniversaLIS and Winglo-LIS Requirements

## Purpose

This repository supports ASTM/CLSI analyzer communication through the upstream `UniversaLIS` project and adds a separate Winglo-specific LIS integration service.

The design goal is to keep upstream `UniversaLIS` reusable and updateable from `roy-harmon/UniversaLIS` while allowing Winglo to integrate with a customer-owned MySQL database.

## Architecture

`UniversaLIS` remains the analyzer communication layer. It reads `config.yml`, opens serial or TCP instrument ports, handles ASTM/CLSI framing and handshaking, sends orders to analyzers, receives result messages, and calls a REST API configured by `RestLisAddress`.

Two REST-compatible backend services can now be used:

- `REST-LIS`: the original SQLite-backed REST API from upstream UniversaLIS.
- `Winglo-LIS`: a new MySQL-backed REST API that implements the endpoints `UniversaLIS` already calls.

`UniversaLIS`, `REST-LIS`, and `LisMessageModels` source code should be treated as upstream-owned. Winglo-specific behavior belongs in `Winglo-LIS`.

```mermaid
flowchart TD
    A[Analyzer] <-->|ASTM over serial/TCP| U[UniversaLIS.exe unchanged upstream module]
    U -->|GET /requests/samples| B{Configured RestLisAddress}
    U -->|GET /requests/samples/sample| B
    U -->|POST /reports| B
    U -->|POST /requests/pending| B
    B --> R[REST-LIS SQLite backend]
    B --> W[Winglo-LIS MySQL backend]
    R --> S[(internal.db)]
    W --> M[(Winglo MySQL 5.7.32)]
```

## Project Scope

- `UniversaLIS`: upstream Windows service/console host for ASTM analyzer communication.
- `REST-LIS`: upstream REST API backed by SQLite `internal.db`.
- `LisMessageModels`: upstream shared models for patient, order, result, query, and message data.
- `Winglo-LIS`: new ASP.NET Core service that adapts Winglo MySQL tables to the RESTLIS-compatible API shape expected by `UniversaLIS`.
- `tests/winglo`: pytest end-to-end tests for `Winglo-LIS` against a MySQL test database.

## Winglo-LIS Requirements

### REST Compatibility

`Winglo-LIS` shall expose the routes used by stock `UniversaLIS`:

| Method | Endpoint | Winglo behavior |
| --- | --- | --- |
| `GET` | `/health` | Return service health and active device identity. |
| `GET` | `/requests/samples` | Push mode: return all `Picked = '0'` orders for configured `MacID`. |
| `GET` | `/requests/samples/{sampleNumber}` | Query mode: return all orders for `MacID + Samplenumber`, regardless of `Picked`. |
| `POST` | `/requests/pending` | Reset supplied orders to `Picked = '0'`. |
| `POST` | `/reports` | Insert/update analyzer results into Winglo result table. |

`UniversaLIS/config.yml` should point at Winglo by setting:

```yaml
RestLisAddress: http://localhost:5005/
```

### Winglo Database Tables

`Winglo-LIS` reads orders from:

```text
mac_patient_information
```

One row represents one device, one sample, and one assay/test.

Logical order key:

```text
MacID + Samplenumber + AssayCode
```

`Winglo-LIS` writes results to:

```text
mac_patient_resultdata
```

Logical result key:

```text
MacID + Samplenumber + AssayCode
```

The MySQL schema is customer-owned. The middleware must not require schema changes, indexes, triggers, or constraints.

### Configuration

`Winglo-LIS/appsettings.json` contains the default configuration. Production deployments should override secrets with environment variables or a secure configuration provider.

Important settings:

| Setting | Purpose |
| --- | --- |
| `Winglo:DeviceId` | Winglo `MacID`; routes orders/results for one analyzer. |
| `Winglo:MachineName` | Value written into result rows. |
| `Winglo:OrderMode` | Operational mode hint: `query`, `push`, or `none`. |
| `Winglo:TimestampFormat` | Must remain `yyyy-MM-dd HH:mm:ss` for Winglo varchar timestamps. |
| `Winglo:DeriveDobFromAge` | Enables ASTM DOB derivation from Winglo `Age`. |
| `Winglo:MarkOrderPickedOnQueryResponse` | Marks query-served orders as `Picked = '1'`. |
| `Winglo:MarkResultPickedOnInsert` | Usually `0`; result is ready for LIS pickup. |
| `Winglo:ResultProcessedValueOnInsertOrUpdate` | Usually `N`; LIS owns final processing. |
| `Winglo:LogUnmappedAssays` | Logs pass-through assay/specimen mappings. |
| `Winglo:OrderNotFoundErrorCode` | Error code for results without matching order context. |
| `Winglo:MySqlConnectionString` | MySQL connection string. |
| `Winglo:MappingDatabasePath` | Optional SQLite assay mapping database path. |
| `Winglo:Mappings` | Optional inline assay/specimen mappings. |

Example run:

```powershell
$env:Winglo__MySqlConnectionString = "Server=localhost;Port=3306;Database=winglo_test;User ID=root;Password=;"
dotnet run --project Winglo-LIS\Winglo-LIS.csproj --urls http://localhost:5005
```

### Order Query Mode

When an analyzer queries for a sample, `UniversaLIS` calls:

```text
GET /requests/samples/{sampleNumber}
```

`Winglo-LIS` shall query:

```sql
SELECT *
FROM mac_patient_information
WHERE MacID = @macId
  AND Samplenumber = @sampleNumber;
```

Rules:

- Do not filter by `Picked` in query mode.
- Return one patient request with one order per assay row.
- Apply LIS-to-device assay/specimen mapping before returning the order.
- If configured, mark each served row as `Picked = '1'`.
- If no order is found, return an empty list so `UniversaLIS` can send its no-information response.

### Order Push Mode

When `UniversaLIS` polls all pending orders, it calls:

```text
GET /requests/samples
```

`Winglo-LIS` shall query:

```sql
SELECT *
FROM mac_patient_information
WHERE MacID = @macId
  AND Picked = '0';
```

Rules:

- Return only unpicked rows.
- Group rows by `MacID + Samplenumber`.
- Return one `O` order record per assay row.
- Mark served rows as `Picked = '1'`.

### Order Field Mapping

Winglo order rows are translated into `PatientRequest` and `OrderRequest` JSON models:

| Winglo field | RESTLIS-compatible field |
| --- | --- |
| `VisitID` | `practicePatientID` |
| `PatientName` | `patientName` |
| `Age` | derived `dob`, when enabled |
| `Sex` | `sex` |
| `Samplenumber` | `orders[].specimenID` |
| `AssayCode` | `orders[].universalTestID`, as `^^^CODE` |
| `SpecimenName` | `orders[].specimenDescriptor` |
| `Flag` | `orders[].priority`, defaulting to `R` |
| `PhysicianName` | `orders[].orderingPhysician` |
| `Remarks` | `orders[].relevantClinicInfo` |

### Age-to-DOB Rule

Winglo stores `Age`, not DOB. `Winglo-LIS` may derive an approximate ASTM DOB only for the outbound analyzer message.

Supported formats:

```text
30
30Y
6M
15D
```

Rules:

- Missing unit means years.
- Output format is `yyyyMMdd`.
- Derived DOB must not be written back to MySQL.
- Invalid age values leave DOB blank and are logged as warnings.

### Assay and Specimen Mapping

`Winglo-LIS` supports:

- Inline mappings from configuration.
- Optional SQLite mappings from `Winglo:MappingDatabasePath`.
- Pass-through behavior with warning logs when no mapping is found.

Order mapping:

```text
LIS AssayCode -> Device AssayCode
LIS SpecimenName -> Device SpecimenName
```

Result reverse mapping:

```text
Device AssayCode -> LIS AssayCode
Device SpecimenName -> LIS SpecimenName
```

Minimum mapping key:

```text
MacID + AssayCode
```

Preferred mapping key:

```text
MacID + AssayCode + SpecimenName
```

### Result Workflow

When `UniversaLIS` receives ASTM results from the analyzer, it posts RESTLIS-compatible patient/order/result JSON to:

```text
POST /reports
```

`Winglo-LIS` shall:

1. Extract sample number from the order `SpecimenID`.
2. Extract device assay code from result `UniversalTestID`.
3. Reverse-map device assay/specimen code to LIS code.
4. Lookup matching order context by `MacID + Samplenumber + AssayCode`.
5. Insert or update `mac_patient_resultdata`.
6. Set `Picked = '0'`.
7. Set `IsProcessed = 'N'`.
8. Set `InsertTime` using `yyyy-MM-dd HH:mm:ss`.

### Result Upsert Rule

Before writing a result, `Winglo-LIS` shall check:

```sql
SELECT UID
FROM mac_patient_resultdata
WHERE MacID = @macId
  AND Samplenumber = @sampleNumber
  AND AssayCode = @assayCode;
```

If found, update the existing row.

If not found, insert a new row.

Repeated or corrected analyzer results must not intentionally create duplicate logical rows.

### Unknown Order Result Rule

If a result arrives without matching order context:

- Do not reject the result.
- Insert or update the result row.
- Leave `VisitID` null or empty.
- Set `ErrorCode = ORDER_NOT_FOUND`.
- Set `Comment` to a truncated message, max 50 characters.
- Log the full warning.

### Field Length Protection

`Winglo-LIS` shall truncate strings before writing to limited MySQL columns.

Important limits:

| Column | Max length |
| --- | --- |
| `MachineName` | 20 |
| `VisitID` | 20 |
| `Samplenumber` | 20 |
| `Unit` | 225 |
| `ResultFlag` | 25 |
| `ResultCompletedTime` | 50 |
| `InsertTime` | 50 |
| `ErrorCode` | 50 |
| `Comment` | 50 |

## Error Handling and Logging

`Winglo-LIS` shall log:

- Service startup and health checks.
- Order query requests.
- Pending-order push requests.
- Number of order rows returned.
- Orders marked picked or reset pending.
- Missing order context for result writes.
- Result insert vs update.
- Unmapped assay/specimen values.
- Invalid age values.
- Invalid ASTM timestamp values.
- MySQL failures.
- Endpoint-level exceptions.

Endpoint handlers must catch unexpected exceptions, log the exception, and return HTTP 500 problem responses.

## End-to-End Workflows

### Winglo Query-Mode Order Sequence

```mermaid
sequenceDiagram
    participant Analyzer
    participant U as UniversaLIS
    participant W as Winglo-LIS
    participant DB as Winglo MySQL

    Analyzer->>U: Query sample S12345
    U->>W: GET /requests/samples/S12345
    W->>DB: SELECT orders WHERE MacID + Samplenumber
    W->>DB: UPDATE served rows SET Picked='1'
    W-->>U: PatientRequest with one O record per assay
    U->>Analyzer: ASTM patient/order response
```

### Winglo Result Sequence

```mermaid
sequenceDiagram
    participant Analyzer
    participant U as UniversaLIS
    participant W as Winglo-LIS
    participant DB as Winglo MySQL

    Analyzer->>U: ASTM result message
    U->>W: POST /reports
    W->>DB: Find order context by MacID + sample + assay
    W->>DB: Check existing result by logical key
    alt existing result
        W->>DB: UPDATE result, Picked='0', IsProcessed='N'
    else new result
        W->>DB: INSERT result, Picked='0', IsProcessed='N'
    end
    W-->>U: 202 Accepted
```

## Customer Site Test Plan

### 1. Pre-Site Preparation

1. Confirm analyzer model, firmware/software version, and LIS mode.
2. Confirm serial/TCP settings for stock `UniversaLIS`.
3. Confirm Winglo MySQL host, port, database, user, and network access.
4. Confirm customer allows `Winglo-LIS` to create no schema changes and only use existing tables.
5. Confirm `MacID`, `MachineName`, sample barcode format, assay codes, specimen names, and result units.
6. Prepare de-identified test orders in `mac_patient_information`.
7. Confirm production logging policy for patient/sample/result data.

### 2. Start Winglo-LIS

1. Configure `Winglo:DeviceId`, `Winglo:MachineName`, and `Winglo:MySqlConnectionString`.
2. Start the service:

```powershell
dotnet run --project Winglo-LIS\Winglo-LIS.csproj --urls http://localhost:5005
```

3. Confirm health:

```powershell
Invoke-RestMethod http://localhost:5005/health
```

### 3. Configure UniversaLIS

Set `UniversaLIS/config.yml`:

```yaml
RestLisAddress: http://localhost:5005/
```

Then configure serial/TCP analyzer settings as usual.

### 4. Validate Winglo Orders

Query a sample:

```powershell
Invoke-RestMethod http://localhost:5005/requests/samples/S12345
```

Expected:

- Response contains one patient for the sample.
- Response contains one order per assay row.
- `UniversalTestID` values are ASTM style, such as `^^^WBC`.
- Served rows are marked `Picked = '1'`.
- Querying the same sample again still returns orders.

Validate push-mode endpoint:

```powershell
Invoke-RestMethod http://localhost:5005/requests/samples
```

Expected:

- Only `Picked = '0'` rows for configured `MacID` are returned.

### 5. Validate Analyzer Workflow

1. Start `UniversaLIS`.
2. Confirm it opens the configured serial or TCP port.
3. Scan/type a known sample on the analyzer.
4. Confirm analyzer query reaches `UniversaLIS`.
5. Confirm `UniversaLIS` calls `Winglo-LIS`.
6. Confirm analyzer receives patient/order data.
7. Run the sample.
8. Confirm analyzer sends result.
9. Confirm `Winglo-LIS` writes or updates `mac_patient_resultdata`.

### 6. Validate Result Rows

Check:

- `MachineName`
- `MacID`
- `VisitID`
- `Samplenumber`
- `AssayCode`
- `Result`
- `Unit`
- `RRange`
- `ResultFlag`
- `ResultCompletedTime`
- `InsertTime`
- `Picked = '0'`
- `IsProcessed = 'N'`

Repeat the same result with a changed value. Expected: existing logical result row is updated, not duplicated.

### 7. Negative Tests

1. Unknown sample query returns empty list.
2. Unknown result order still inserts result with `ORDER_NOT_FOUND`.
3. Invalid age logs a warning and leaves DOB blank.
4. Unmapped assay logs a warning and passes through original code.
5. MySQL unavailable returns HTTP 500 and logs an error.
6. Long error/comment values are truncated before database write.

## Pytest Integration Tests

The pytest suite is located in:

```text
tests/winglo/test_winglo_integration.py
```

Install test dependencies:

```powershell
python -m pip install pytest pymysql
```

Set test database variables:

```powershell
$env:WINGLO_TEST_MYSQL_HOST = "localhost"
$env:WINGLO_TEST_MYSQL_PORT = "3306"
$env:WINGLO_TEST_MYSQL_USER = "root"
$env:WINGLO_TEST_MYSQL_PASSWORD = ""
$env:WINGLO_TEST_MYSQL_DATABASE = "winglo_test"
```

Run:

```powershell
python -m pytest tests\winglo -q
```

The tests create `mac_patient_information` and `mac_patient_resultdata` if missing. They delete only test rows where:

```text
MacID = 'BC700'
```

Current test coverage:

- Query mode returns all assays and marks rows picked.
- Query mode can re-serve already picked rows.
- Push endpoint returns only unpicked rows.
- Results are inserted and then updated by logical key.
- Unknown-order results are inserted with `ORDER_NOT_FOUND`.

## Acceptance Criteria

The implementation is acceptable when:

- Stock `UniversaLIS` can point `RestLisAddress` to `Winglo-LIS`.
- Winglo query mode returns all orders for `MacID + Samplenumber` regardless of `Picked`.
- Winglo push mode returns only `Picked = '0'` rows.
- Served Winglo orders are marked `Picked = '1'`.
- Multiple assays for one sample produce multiple order records.
- Age-to-DOB derivation works for `30`, `30Y`, `6M`, and `15D`.
- Assay/specimen mappings are applied or logged as pass-through.
- Results upsert by `MacID + Samplenumber + AssayCode`.
- Updated results reset `Picked = '0'` and `IsProcessed = 'N'`.
- Unknown-order results are stored with `ORDER_NOT_FOUND`.
- MySQL field length limits are protected.
- `dotnet build Winglo-LIS\Winglo-LIS.csproj -v minimal` succeeds.
- Pytest integration tests pass against a provided MySQL test database.

## Production Readiness Notes

- Do not modify upstream `UniversaLIS` unless a future upstream-friendly extension is intentionally planned.
- Keep Winglo behavior in `Winglo-LIS`.
- Use de-identified test data until customer approval for live data.
- Store MySQL credentials outside source-controlled files.
- Confirm customer backup and retention policy for Winglo MySQL tables.
- Confirm log retention and PHI handling policy.
- Document analyzer LIS settings with screenshots or exported configuration.
- Keep a rollback plan that points `UniversaLIS` back to the prior `RestLisAddress` or disables LIS mode on the analyzer.
