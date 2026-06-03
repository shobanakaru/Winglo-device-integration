import json
import os
import socket
import subprocess
import time
import urllib.error
import urllib.request

import pytest

pymysql = None


REQUIRED_ENV = [
    "WINGLO_TEST_MYSQL_HOST",
    "WINGLO_TEST_MYSQL_USER",
    "WINGLO_TEST_MYSQL_DATABASE",
]


def require_mysql_env():
    global pymysql
    if pymysql is None:
        try:
            import pymysql as pymysql_module
        except ModuleNotFoundError:
            pytest.skip("Missing optional Python dependency: pymysql")
        pymysql = pymysql_module

    missing = [name for name in REQUIRED_ENV if not os.getenv(name)]
    if missing:
        pytest.skip(f"Missing MySQL test environment variables: {', '.join(missing)}")


@pytest.fixture(scope="session")
def mysql_config():
    require_mysql_env()
    return {
        "host": os.environ["WINGLO_TEST_MYSQL_HOST"],
        "port": int(os.getenv("WINGLO_TEST_MYSQL_PORT", "3306")),
        "user": os.environ["WINGLO_TEST_MYSQL_USER"],
        "password": os.getenv("WINGLO_TEST_MYSQL_PASSWORD", ""),
        "database": os.environ["WINGLO_TEST_MYSQL_DATABASE"],
        "charset": "utf8mb4",
        "autocommit": True,
    }


@pytest.fixture(scope="session")
def mysql_conn(mysql_config):
    conn = pymysql.connect(**mysql_config)
    try:
        create_tables(conn)
        yield conn
    finally:
        conn.close()


@pytest.fixture()
def clean_winglo_rows(mysql_conn):
    with mysql_conn.cursor() as cursor:
        cursor.execute("DELETE FROM mac_patient_resultdata WHERE MacID = 'BC700'")
        cursor.execute("DELETE FROM mac_patient_information WHERE MacID = 'BC700'")
    yield
    with mysql_conn.cursor() as cursor:
        cursor.execute("DELETE FROM mac_patient_resultdata WHERE MacID = 'BC700'")
        cursor.execute("DELETE FROM mac_patient_information WHERE MacID = 'BC700'")


@pytest.fixture(scope="session")
def app_url(mysql_config):
    port = get_free_port()
    url = f"http://127.0.0.1:{port}"
    connection_string = (
        f"Server={mysql_config['host']};"
        f"Port={mysql_config['port']};"
        f"Database={mysql_config['database']};"
        f"User ID={mysql_config['user']};"
        f"Password={mysql_config['password']};"
    )
    env = os.environ.copy()
    env["ASPNETCORE_URLS"] = url
    env["Winglo__DeviceId"] = "BC700"
    env["Winglo__MachineName"] = "MindrayBC700"
    env["Winglo__MySqlConnectionString"] = connection_string
    env["Winglo__TimestampFormat"] = "yyyy-MM-dd HH:mm:ss"
    env["Winglo__Mappings__0__MacID"] = "BC700"
    env["Winglo__Mappings__0__LISAssayCode"] = "WBC"
    env["Winglo__Mappings__0__DeviceAssayCode"] = "WBC"
    env["Winglo__Mappings__0__LISSpecimenName"] = "Blood"
    env["Winglo__Mappings__0__DeviceSpecimenName"] = "Blood"

    proc = subprocess.Popen(
        ["dotnet", "run", "--project", "Winglo-LIS/Winglo-LIS.csproj", "--no-build"],
        cwd=repo_root(),
        env=env,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    )
    try:
        wait_for_health(url, proc)
        yield url
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            proc.kill()


def test_query_mode_returns_all_assays_and_marks_picked(app_url, mysql_conn, clean_winglo_rows):
    seed_orders(mysql_conn)

    response = http_json("GET", f"{app_url}/requests/samples/S12345")

    assert len(response) == 1
    assert response[0]["practicePatientID"] == "TEST123"
    assert response[0]["patientName"] == "TEST PATIENT"
    assert len(response[0]["orders"]) == 3
    assert {order["universalTestID"] for order in response[0]["orders"]} == {"^^^WBC", "^^^HGB", "^^^PLT"}

    with mysql_conn.cursor() as cursor:
        cursor.execute(
            "SELECT COUNT(*) FROM mac_patient_information WHERE MacID = 'BC700' AND Samplenumber = 'S12345' AND Picked = '1'"
        )
        assert cursor.fetchone()[0] == 3

    repeated_response = http_json("GET", f"{app_url}/requests/samples/S12345")
    assert len(repeated_response) == 1
    assert len(repeated_response[0]["orders"]) == 3


def test_push_mode_endpoint_returns_only_unpicked_orders(app_url, mysql_conn, clean_winglo_rows):
    seed_orders(mysql_conn)
    with mysql_conn.cursor() as cursor:
        cursor.execute(
            "UPDATE mac_patient_information SET Picked = '1' WHERE MacID = 'BC700' AND Samplenumber = 'S12345' AND AssayCode = 'HGB'"
        )

    response = http_json("GET", f"{app_url}/requests/samples")

    assert len(response) == 1
    assert {order["universalTestID"] for order in response[0]["orders"]} == {"^^^WBC", "^^^PLT"}


def test_results_are_inserted_then_updated_by_logical_key(app_url, mysql_conn, clean_winglo_rows):
    seed_orders(mysql_conn)

    http_json("POST", f"{app_url}/reports", body=result_payload("S12345", "WBC", "8.5"))

    row = fetch_result(mysql_conn, "S12345", "WBC")
    assert row["VisitID"] == "TEST123"
    assert row["Result"] == "8.5"
    assert row["Picked"] == "0"
    assert row["IsProcessed"] == "N"
    assert row["ResultCompletedTime"] == "2026-05-31 15:42:10"

    http_json("POST", f"{app_url}/reports", body=result_payload("S12345", "WBC", "8.6"))

    with mysql_conn.cursor(pymysql.cursors.DictCursor) as cursor:
        cursor.execute(
            "SELECT COUNT(*) AS CountValue FROM mac_patient_resultdata WHERE MacID = 'BC700' AND Samplenumber = 'S12345' AND AssayCode = 'WBC'"
        )
        assert cursor.fetchone()["CountValue"] == 1

    updated = fetch_result(mysql_conn, "S12345", "WBC")
    assert updated["Result"] == "8.6"
    assert updated["Picked"] == "0"
    assert updated["IsProcessed"] == "N"


def test_unknown_order_result_is_still_inserted_with_error(app_url, mysql_conn, clean_winglo_rows):
    http_json("POST", f"{app_url}/reports", body=result_payload("UNKNOWN1", "GLU", "101"))

    row = fetch_result(mysql_conn, "UNKNOWN1", "GLU")
    assert row["VisitID"] in (None, "")
    assert row["ErrorCode"] == "ORDER_NOT_FOUND"
    assert row["Picked"] == "0"
    assert row["IsProcessed"] == "N"
    assert len(row["Comment"]) <= 50


def create_tables(conn):
    with conn.cursor() as cursor:
        cursor.execute(
            """
            CREATE TABLE IF NOT EXISTS mac_patient_information (
              UID int NOT NULL AUTO_INCREMENT,
              MacID varchar(20) DEFAULT NULL,
              VisitID varchar(20) DEFAULT NULL,
              Samplenumber varchar(20) DEFAULT NULL,
              PatientName varchar(255) DEFAULT NULL,
              Age varchar(25) DEFAULT NULL,
              Sex varchar(25) DEFAULT NULL,
              AssayCode varchar(25) DEFAULT NULL,
              SpecimenName varchar(255) DEFAULT NULL,
              Flag varchar(255) DEFAULT NULL,
              InsertAt varchar(255) DEFAULT NULL,
              Picked varchar(255) NOT NULL DEFAULT '0',
              PhysicianName varchar(255) DEFAULT NULL,
              ClientName varchar(255) DEFAULT NULL,
              Remarks varchar(255) DEFAULT NULL,
              PRIMARY KEY (UID)
            );
            """
        )
        cursor.execute(
            """
            CREATE TABLE IF NOT EXISTS mac_patient_resultdata (
              UID int NOT NULL AUTO_INCREMENT,
              Location varchar(255) DEFAULT NULL,
              MachineName varchar(20) DEFAULT NULL,
              MacID varchar(255) DEFAULT NULL,
              VisitID varchar(20) DEFAULT NULL,
              Samplenumber varchar(20) DEFAULT NULL,
              SampleCollectedTime varchar(25) DEFAULT NULL,
              AssayCode varchar(255) DEFAULT NULL,
              Result varchar(255) DEFAULT NULL,
              Unit varchar(225) DEFAULT NULL,
              RRange varchar(255) DEFAULT NULL,
              ResultType varchar(255) DEFAULT NULL,
              ResultFlag varchar(25) DEFAULT NULL,
              ResultCompletedTime varchar(50) DEFAULT NULL,
              InsertTime varchar(50) DEFAULT NULL,
              Picked char(1) NOT NULL,
              PickedAt varchar(50) DEFAULT NULL,
              ErrorCode varchar(50) DEFAULT NULL,
              Comment varchar(50) DEFAULT NULL,
              IsProcessed char(1) DEFAULT 'N',
              ProcessedAt datetime DEFAULT NULL,
              PRIMARY KEY (UID)
            );
            """
        )


def seed_orders(conn):
    rows = [
        ("BC700", "TEST123", "S12345", "TEST PATIENT", "30Y", "M", "WBC", "Blood", "R"),
        ("BC700", "TEST123", "S12345", "TEST PATIENT", "30Y", "M", "HGB", "Blood", "R"),
        ("BC700", "TEST123", "S12345", "TEST PATIENT", "30Y", "M", "PLT", "Blood", "R"),
    ]
    with conn.cursor() as cursor:
        cursor.executemany(
            """
            INSERT INTO mac_patient_information
            (MacID, VisitID, Samplenumber, PatientName, Age, Sex, AssayCode, SpecimenName, Flag, InsertAt, Picked, PhysicianName, ClientName, Remarks)
            VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, '2026-05-31 15:00:00', '0', 'DR TEST', 'CLIENT A', 'pytest sample')
            """,
            rows,
        )


def result_payload(sample_number, assay_code, value):
    return [
        {
            "practicePatientID": "TEST123",
            "patientName": "TEST PATIENT",
            "orders": [
                {
                    "specimenID": sample_number,
                    "universalTestID": f"^^^{assay_code}",
                    "results": [
                        {
                            "universalTestID": f"^^^{assay_code}",
                            "resultValue": value,
                            "unit": "10^3/uL",
                            "refRange": "4.0-10.0",
                            "abnormal": "N",
                            "resStatus": "F",
                            "testEnd": "20260531154210",
                            "instrumentID": "BC700",
                        }
                    ],
                }
            ],
        }
    ]


def fetch_result(conn, sample_number, assay_code):
    with conn.cursor(pymysql.cursors.DictCursor) as cursor:
        cursor.execute(
            """
            SELECT *
            FROM mac_patient_resultdata
            WHERE MacID = 'BC700'
              AND Samplenumber = %s
              AND AssayCode = %s
            """,
            (sample_number, assay_code),
        )
        row = cursor.fetchone()
    assert row is not None
    return row


def http_json(method, url, body=None):
    data = None if body is None else json.dumps(body).encode("utf-8")
    request = urllib.request.Request(url, data=data, method=method)
    request.add_header("Content-Type", "application/json")
    with urllib.request.urlopen(request, timeout=20) as response:
        payload = response.read()
        if not payload:
            return None
        return json.loads(payload.decode("utf-8"))


def wait_for_health(url, proc):
    deadline = time.time() + 45
    last_error = None
    while time.time() < deadline:
        if proc.poll() is not None:
            output = proc.stdout.read() if proc.stdout else ""
            raise RuntimeError(f"Winglo-LIS exited early with code {proc.returncode}:\n{output}")
        try:
            http_json("GET", f"{url}/health")
            return
        except (urllib.error.URLError, TimeoutError, ConnectionError) as exc:
            last_error = exc
            time.sleep(0.5)
    raise RuntimeError(f"Winglo-LIS did not become healthy: {last_error}")


def get_free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def repo_root():
    return os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
