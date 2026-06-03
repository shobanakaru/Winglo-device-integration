# Winglo-LIS Integration Tests

These pytest tests exercise `Winglo-LIS` end to end against a MySQL test database.

Install Python test dependencies:

```powershell
python -m pip install pytest pymysql
```

Set the database connection variables:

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

The tests create `mac_patient_information` and `mac_patient_resultdata` if they do not exist. They delete only rows where `MacID = 'BC700'`.

## UniversaLIS Analyzer Simulator (TCP)

Use this when you want to verify whether UniversaLIS and an analyzer can communicate over ASTM/CLSI TCP framing (`ENQ/ACK/STX...ETX/EOT`).

1. In `UniversaLIS/config.yml`, enable the `Tcp` block and set `Socket` (for example `5678`) and `Password` as needed.
2. Start UniversaLIS.
3. Run the simulator:

```powershell
python tests\winglo\universalis_analyzer_simulator.py --host 127.0.0.1 --port 5678 --mode full
```

Useful modes:

- `--mode probe`: only checks `ENQ -> ACK` handshake.
- `--mode push-results`: sends one ASTM result message to UniversaLIS.
- `--mode listen`: waits for UniversaLIS-initiated outbound transmission and ACKs frames.
- `--mode full`: probe + push one result + listen for outbound traffic.

If you configured a non-empty `Tcp.Password` in UniversaLIS, pass the same value:

```powershell
python tests\winglo\universalis_analyzer_simulator.py --port 5678 --password "your-password" --mode push-results
```
