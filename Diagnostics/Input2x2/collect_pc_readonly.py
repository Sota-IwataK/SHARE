#!/usr/bin/env python3
"""Read ROS graph, params, process domains and receive-only topic rates.

Run separately on each Linux ROS PC in its existing ROS environment. This
script does not start/stop production nodes, set params, source shell files,
publish messages, connect to the Endpoint TCP port, or change ROS_DOMAIN_ID.
All ROS operations are the CLI list/info/get/hz/echo read operations below.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

ENV_KEYS = ("ROS_DOMAIN_ID", "ROS_DISTRO", "RMW_IMPLEMENTATION", "ROS_LOCALHOST_ONLY",
            "ROS_AUTOMATIC_DISCOVERY_RANGE", "ROS_STATIC_PEERS", "CYCLONEDDS_URI",
            "FASTRTPS_DEFAULT_PROFILES_FILE", "ROS_NAMESPACE", "AMENT_PREFIX_PATH")
PROCESS_MARKERS = ("default_server_endpoint", "ros_tcp_endpoint", "amir_multi_user_input_router",
                   "amir_palm_ik", "amir_real_command_bridge")
LEAVES = ("palm_pose", "palm_pose_world", "palm_pose_control_center_world",
          "palm_pose_hmd_relative", "right_hand_mecanum_input", "gripper_cmd", "robot_target")
INPUT_TYPES = {
    "palm_pose": "geometry_msgs/msg/PoseStamped",
    "gripper_cmd": "std_msgs/msg/String",
    "right_hand_mecanum_input": "std_msgs/msg/Float32MultiArray",
}


def utc():
    return datetime.now(timezone.utc).isoformat()


def run(args, seconds=8):
    start = utc()
    try:
        # Preserve the existing ROS environment; unbuffer only this CLI child
        # so a bounded hz sample is retained when its timeout expires.
        child_env = dict(os.environ, PYTHONUNBUFFERED="1")
        p = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                           universal_newlines=True, timeout=seconds, env=child_env)
        return dict(args=args, start_utc=start, end_utc=utc(), exit_code=p.returncode,
                    stdout=p.stdout, stderr=p.stderr, timed_out=False)
    except subprocess.TimeoutExpired as exc:
        def text(value):
            return value.decode("utf-8", "replace") if isinstance(value, bytes) else (value or "")
        return dict(args=args, start_utc=start, end_utc=utc(), exit_code=None,
                    stdout=text(exc.stdout), stderr=text(exc.stderr), timed_out=True)
    except OSError as exc:
        return dict(args=args, start_utc=start, end_utc=utc(), error=str(exc))


def processes():
    result = []
    for directory in Path("/proc").glob("[0-9]*"):
        try:
            command = (directory / "cmdline").read_bytes().replace(b"\0", b" ").decode("utf-8", "replace")
            matches = [m for m in PROCESS_MARKERS if m in command]
            if not matches:
                continue
            row = dict(pid=int(directory.name), component_matches=matches)
            try:
                env = dict(part.split(b"=", 1) for part in (directory / "environ").read_bytes().split(b"\0") if b"=" in part)
                row["environment"] = {k: env[k.encode()].decode("utf-8", "replace") for k in ENV_KEYS if k.encode() in env}
                row["domain_note"] = "ROS_DOMAIN_ID absent means default domain 0 unless set by code"
            except (OSError, ValueError) as exc:
                row["environment_unavailable"] = str(exc)
            # Deliberately omit full arguments, which may contain credentials.
            result.append(row)
        except OSError:
            pass
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--label", required=True, choices=["A", "B"])
    parser.add_argument("--out", required=True, type=Path, help="New output directory; existing paths are refused")
    parser.add_argument("--seconds", type=int, default=12, choices=range(5, 61), metavar="5..60")
    parser.add_argument("--ros-workspace", type=Path, help="Optional source checkout; hashes are not proof of running code identity")
    parser.add_argument("--test-id", default="UNSPECIFIED")
    parser.add_argument("--stage", default="UNSPECIFIED", help="Use the same T0..T6 stage and test id as the Quest profiles")
    parser.add_argument("--start-utc", help="Optional common ISO8601 UTC sampling start, e.g. 2026-11-20T03:00:00Z")
    args = parser.parse_args()
    if sys.platform != "linux":
        parser.error("Run this collector on the Linux ROS PC, not Windows or Quest")
    if not shutil.which("ros2"):
        parser.error("ros2 is unavailable in this shell; use the existing ROS environment")
    if args.out.exists():
        parser.error("Output exists; choose a new directory")
    args.out.mkdir(parents=True)
    def save(name, data):
        (args.out / (name + ".json")).write_text(json.dumps(data, indent=2), encoding="utf-8")

    save("environment", dict(label=args.label, test_id=args.test_id, stage=args.stage, time_utc=utc(), hostname=os.uname().nodename,
                             environment={k: os.environ[k] for k in ENV_KEYS if k in os.environ},
                             process_environments=processes(), receive_only=True))
    save("network", [run(["ip", "-br", "addr"]), run(["ip", "route"]),
                     run(["ss", "-tnp", "( sport = :10000 or dport = :10000 )"])])
    save("clock", run(["timedatectl", "show", "-p", "NTPSynchronized", "-p", "TimeUSec"]))
    nodes = run(["ros2", "node", "list"])
    topics = run(["ros2", "topic", "list", "-t"])
    save("nodes", nodes)
    save("topics", topics)
    relevant_nodes = [n.strip() for n in nodes.get("stdout", "").splitlines()
                      if n.strip().startswith("/") and any(s in n.lower() for s in ("endpoint", "router", "palm", "gripper", "mecanum", "command_bridge"))]
    save("node_info", [run(["ros2", "node", "info", node]) for node in sorted(set(relevant_nodes))])
    routers = [line.strip() for line in nodes.get("stdout", "").splitlines()
               if line.strip().endswith("/amir_multi_user_input_router")]
    params = ("routing_mode", "active_user_id", "single_user_id", "amir_active_user_id",
              "rover_active_user_id", "drone_active_user_id", "user_ids", "user_topic_prefix",
              "palm_pose_output_topic", "palm_pose_world_output_topic", "target_timeout_sec")
    save("router_params", dict(node_name_counts={n: routers.count(n) for n in set(routers)},
         warning="Duplicate node names make CLI parameter attribution ambiguous; CLI graph may be cached",
         reads=[run(["ros2", "param", "get", node, parameter])
                for node in sorted(set(routers)) for parameter in params]))
    available = set(line.split(" ", 1)[0] for line in topics.get("stdout", "").splitlines() if line.startswith("/"))
    wanted = {"/" + leaf for leaf in LEAVES}
    wanted.update("/share/users/user_{}/{}".format(user, leaf) for user in (1, 2, 3) for leaf in LEAVES)
    wanted.update(("/amir/right_hand_mecanum_input", "/amir/gripper_cmd", "/grasp_command"))
    # Include non-default/namespaced output topics discovered in the graph.
    wanted.update(t for t in available if any(t.endswith("/" + leaf) for leaf in LEAVES))
    present = sorted(wanted & available)
    with ThreadPoolExecutor(max_workers=5) as pool:
        info = list(pool.map(lambda topic: run(["ros2", "topic", "info", "-v", topic]), present))
    save("topic_publishers", dict(missing=sorted(wanted - available), reads=info))
    measured = [t for t in present if any(t.endswith("/" + leaf) for leaf in ("palm_pose", "robot_target", "gripper_cmd", "grasp_command", "right_hand_mecanum_input"))]
    # Start typed subscribers even if an operator has yet to join and register a publisher.
    # Sample both namespaces to reveal unexpected cross-PC traffic.
    typed = [
        ("/share/users/user_{}/{}".format(user, leaf), msg_type)
        for user in (1, 2) for leaf, msg_type in INPUT_TYPES.items()
    ]
    if args.start_utc:
        start = datetime.fromisoformat(args.start_utc.replace("Z", "+00:00"))
        if start.tzinfo is None:
            parser.error("--start-utc must include a timezone")
        while datetime.now(timezone.utc) < start:
            time.sleep(max(0., min(1., (start - datetime.now(timezone.utc)).total_seconds())))
    save("sampling_start", dict(test_id=args.test_id, stage=args.stage, time_utc=utc(),
                                topics=measured, typed_input_samples=typed, coordinated_start=args.start_utc))
    with ThreadPoolExecutor(max_workers=max(1, len(measured) + len(typed))) as pool:
        rate_jobs = [pool.submit(run, ["ros2", "topic", "hz", topic, "--window", "30"], args.seconds)
                     for topic in measured]
        echo_jobs = [pool.submit(run, ["ros2", "topic", "echo", topic, msg_type,
                                      "--qos-reliability", "best_effort", "--qos-durability", "volatile"],
                                 args.seconds) for topic, msg_type in typed]
        rates = [job.result() for job in rate_jobs]
        input_samples = [job.result() for job in echo_jobs]
    save("rates", dict(duration_seconds=args.seconds,
                       note="Timeout ends the bounded receive-only sample; no output means N/A, not proven 0 Hz. Measured rate is subscriber-observed.",
                       reads=rates))
    counts = []
    for (topic, msg_type), result in zip(typed, input_samples):
        documents = re.split(r"^---\s*$", result.get("stdout", ""), flags=re.MULTILINE)[:-1]
        row = dict(topic=topic, type=msg_type, complete_messages=len(documents),
                   evidence_state="OBSERVED" if documents else "N/A")
        if msg_type == INPUT_TYPES["gripper_cmd"]:
            row["open"] = sum(bool(re.search(r"^data:\s*open\s*$", d, re.MULTILINE)) for d in documents)
            row["close"] = sum(bool(re.search(r"^data:\s*close\s*$", d, re.MULTILINE)) for d in documents)
        if msg_type == INPUT_TYPES["right_hand_mecanum_input"]:
            values = []
            for document in documents:
                vector = re.search(r"^data:\s*\n((?:\s*-\s*[^\n]+\n?){4})", document, re.MULTILINE)
                if vector:
                    try:
                        values.append([float(v) for v in re.findall(r"^\s*-\s*(\S+)", vector.group(1), re.MULTILINE)])
                    except ValueError:
                        pass
            row["active"] = sum(len(v) == 4 and v[0] == 1 for v in values)
            row["stop"] = sum(v == [0., 0., 0., 0.] for v in values)
            row["last4"] = values[-1] if values and len(values[-1]) == 4 else None
        counts.append(row)
    save("three_input_samples", dict(note="Receive-only typed samples during the same window as hz. Zero complete messages is N/A.",
                                    counts=counts, reads=input_samples))
    with ThreadPoolExecutor(max_workers=5) as pool:
        samples = list(pool.map(lambda topic: run(["ros2", "topic", "echo", topic, "--once"], 5), measured))
    save("first_messages", samples)
    log_root = Path.home() / ".ros/log/latest"
    evidence = []
    if log_root.exists():
        markers = ("Rejected palm_pose", "RegisterPublisher(", "Connection from ", "Disconnected from ",
                   "active_user_id", "has conflict", "robot_target changed", "ROS_TCP")
        for log in log_root.rglob("*.log"):
            try:
                # Keep only a bounded tail, not arbitrary private log contents.
                with log.open("rb") as stream:
                    stream.seek(max(0, log.stat().st_size - 4 * 1024 * 1024))
                    lines = stream.read().decode("utf-8", "replace").splitlines()
                hits = [line for line in lines if any(m in line for m in markers)]
                evidence.append(dict(path=str(log), lines=hits[-200:]))
            except OSError as exc:
                evidence.append(dict(path=str(log), error=str(exc)))
    save("existing_log_excerpts", evidence)
    hashes = []
    if args.ros_workspace:
        for relative in ("src/amir_irt_mro/amir_irt_mro/amir_multi_user_input_router.py",
                         "src/ROS-TCP-Endpoint/ros_tcp_endpoint/server.py",
                         "src/ROS-TCP-Endpoint/ros_tcp_endpoint/client.py"):
            path = args.ros_workspace / relative
            if path.is_file():
                hashes.append(dict(path=str(path), sha256=hashlib.sha256(path.read_bytes()).hexdigest()))
    save("source_hashes", hashes)
    save("completion", dict(time_utc=utc(), scope="read-only live ROS queries; no control publications or config changes",
                            warning="No rate/rejection/root cause is automatically marked PASS. Review collected evidence."))
    print(str(args.out.resolve()))
    return 0


if __name__ == "__main__":
    sys.exit(main())
