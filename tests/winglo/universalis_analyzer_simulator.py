import argparse
import socket
import sys
import time
from datetime import datetime

ACK = b"\x06"
CR = b"\x0D"
ENQ = b"\x05"
EOT = b"\x04"
ETX = b"\x03"
LF = b"\x0A"
NAK = b"\x15"
STX = b"\x02"


def now_stamp() -> str:
    return datetime.now().strftime("%Y-%m-%d %H:%M:%S")


def printable(data: bytes) -> str:
    symbols = {
        0x02: "<STX>",
        0x03: "<ETX>",
        0x04: "<EOT>",
        0x05: "<ENQ>",
        0x06: "<ACK>",
        0x0A: "<LF>",
        0x0D: "<CR>",
        0x15: "<NAK>",
        0x17: "<ETB>",
    }
    out = []
    for b in data:
        out.append(symbols.get(b, chr(b) if 32 <= b <= 126 else f"<0x{b:02X}>"))
    return "".join(out)


def log(direction: str, payload: bytes) -> None:
    print(f"[{now_stamp()}] {direction} {printable(payload)}")


def astm_checksum(frame_without_checksum: bytes) -> str:
    if not frame_without_checksum.startswith(STX):
        raise ValueError("Frame must start with STX")
    # ASTM checksum is computed from first byte after STX through ETX inclusive.
    total = sum(frame_without_checksum[1:]) & 0xFF
    return f"{total:02X}"


def build_frame(frame_no: int, record: str) -> bytes:
    if frame_no < 0 or frame_no > 7:
        raise ValueError("Frame number must be between 0 and 7")
    body = str(frame_no).encode("ascii") + record.encode("ascii") + CR + ETX
    partial = STX + body
    return partial + astm_checksum(partial).encode("ascii") + CR + LF


def recv_exact(sock: socket.socket, timeout_seconds: float) -> bytes:
    sock.settimeout(timeout_seconds)
    data = sock.recv(65535)
    if not data:
        raise ConnectionError("Connection closed by UniversaLIS")
    return data


def wait_for_control(sock: socket.socket, expected: bytes, timeout_seconds: float, hint: str) -> None:
    data = recv_exact(sock, timeout_seconds)
    log("RECV", data)
    if expected not in data:
        raise RuntimeError(f"Expected {hint}, got: {printable(data)}")


def send_frame_and_expect_ack(sock: socket.socket, frame: bytes, timeout_seconds: float) -> None:
    sock.sendall(frame)
    log("SEND", frame)
    wait_for_control(sock, ACK, timeout_seconds, "<ACK>")


def send_results_message(
    sock: socket.socket,
    password: str,
    sample_id: str,
    test_code: str,
    result_value: str,
    instrument_id: str,
    timeout_seconds: float,
) -> None:
    header = f"H|\\^&||{password}|{instrument_id}|||||P|1"
    patient = "P|1"
    order = f"O|1|{sample_id}||^^^{test_code}|||||||||||||||||Q"
    result = f"R|1|^^^{test_code}|{result_value}|||N|||F|||{datetime.now().strftime('%Y%m%d%H%M%S')}|{instrument_id}"
    terminator = "L|1|N"
    records = [header, patient, order, result, terminator]

    sock.sendall(ENQ)
    log("SEND", ENQ)
    wait_for_control(sock, ACK, timeout_seconds, "<ACK>")

    frame_no = 1
    for record in records:
        frame = build_frame(frame_no, record)
        send_frame_and_expect_ack(sock, frame, timeout_seconds)
        frame_no = (frame_no + 1) % 8

    sock.sendall(EOT)
    log("SEND", EOT)


def handle_host_transmission(sock: socket.socket, timeout_seconds: float) -> None:
    print(f"[{now_stamp()}] Waiting for UniversaLIS transmission...")
    while True:
        data = recv_exact(sock, timeout_seconds)
        log("RECV", data)

        if ENQ in data:
            sock.sendall(ACK)
            log("SEND", ACK)
            continue

        if data.startswith(STX):
            sock.sendall(ACK)
            log("SEND", ACK)
            continue

        if EOT in data:
            print(f"[{now_stamp()}] Host transmission completed.")
            return


def probe_handshake(sock: socket.socket, timeout_seconds: float) -> None:
    sock.sendall(ENQ)
    log("SEND", ENQ)
    wait_for_control(sock, ACK, timeout_seconds, "<ACK>")
    sock.sendall(EOT)
    log("SEND", EOT)
    print(f"[{now_stamp()}] Handshake probe successful.")


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Simple ASTM analyzer simulator for UniversaLIS TCP connectivity checks."
    )
    parser.add_argument("--host", default="127.0.0.1", help="UniversaLIS host (default: 127.0.0.1)")
    parser.add_argument("--port", type=int, default=5678, help="UniversaLIS TCP port (default: 5678)")
    parser.add_argument("--password", default="", help="Must match UniversaLIS Tcp.Password")
    parser.add_argument("--instrument-id", default="SIMULATOR", help="Analyzer sender id text")
    parser.add_argument("--sample-id", default="SIM0001", help="Sample id used in result payload")
    parser.add_argument("--test-code", default="WBC", help="Test code used in result payload")
    parser.add_argument("--result", default="8.5", help="Result value sent in result payload")
    parser.add_argument("--timeout", type=float, default=10.0, help="Socket timeout seconds")
    parser.add_argument(
        "--mode",
        choices=["probe", "push-results", "listen", "full"],
        default="full",
        help="probe=handshake only, push-results=send ASTM message, listen=receive host transmission, full=all",
    )
    parser.add_argument(
        "--listen-seconds",
        type=int,
        default=30,
        help="In full mode, how long to keep listening for host-initiated transmission",
    )
    args = parser.parse_args()

    try:
        with socket.create_connection((args.host, args.port), timeout=args.timeout) as sock:
            print(f"[{now_stamp()}] Connected to UniversaLIS at {args.host}:{args.port}")

            if args.mode in ("probe", "full"):
                probe_handshake(sock, args.timeout)

            if args.mode in ("push-results", "full"):
                send_results_message(
                    sock=sock,
                    password=args.password,
                    sample_id=args.sample_id,
                    test_code=args.test_code,
                    result_value=args.result,
                    instrument_id=args.instrument_id,
                    timeout_seconds=args.timeout,
                )
                print(f"[{now_stamp()}] Result message sent successfully.")

            if args.mode in ("listen", "full"):
                end_at = time.time() + max(args.listen_seconds, 1)
                while time.time() < end_at:
                    remaining = max(end_at - time.time(), 0.5)
                    try:
                        handle_host_transmission(sock, min(args.timeout, remaining))
                    except (socket.timeout, TimeoutError):
                        continue
                print(f"[{now_stamp()}] Listen window finished.")

        return 0
    except Exception as exc:
        print(f"[{now_stamp()}] ERROR: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
