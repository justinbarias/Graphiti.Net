"""Runs the flow cases of the judge on the SQL Server driver and compares each result with the golden file.

    python3 -B spikes/sqlserver/validate_flows.py [--filter TEXT] [--verbose] [--out FILE] [--dump FOLDER]

The script imports the judge runner (port/judge/run.py) and changes no file of the judge. It starts the host
tests/Graphiti.Net.SqlServer.Validation, which speaks the protocol of the judge host with the SQL Server driver.

What it compares, for each step of a case: the return value or the error, and the three capture lists `llm`, `embed`,
and `rerank`. It leaves out `queries`, because that list holds Cypher and this driver sends none.
It compares the graph dump after these changes on both sides: a property that only one Neo4j save path writes is
removed (see GRAPH_ONLY_NEO4J).

A UUID in a golden file has a name that the judge made from each place where the UUID is, the queries too. The
script cannot make the same names without the queries. It thus gives each UUID of the result a golden name in three
passes: by the content of the object that owns the UUID, by the names of the UUIDs that the object points at, and
by the place in the document. It reports a difference only where the two documents then differ.
A fixed UUID of the case gets its name from the input of the case and the golden file alone (see `input_anchors`),
so a read that returns the wrong object of the case shows as a difference. `input_anchors` names the two limits.
For a UUID that the run makes, the names are a limit of the method: an object with the wrong uuid and the right content gets the golden name. The
`identity` checks cover the reads by uuid and the groups, because they do not use the names.

The kind of a step:
    same               the step is equal
    identity           a read by uuid returned another uuid, or a call returned an object of a group that it did
                       not name. This check reads the raw result and needs no golden file and no UUID name.
    neo4j_error        the golden file has an error class of the Neo4j server, which this driver cannot raise
    after_neo4j_error  a difference in a case after such an error (the golden graph is in another state). The
                       script does not prove that the error is the cause. A person reads these steps.
    order              the same items in another order
    error, ret         another error or another return value
    model_calls        the return value is equal, and a captured call of a model differs

Each case gets a new host process, as in the judge (upstream defect U8).

`--skip-neo4j-errors` does not run a step whose golden result is an error of the Neo4j server. A step with the label
`after_neo4j_error` in the normal run that is equal in this run differs only because the error step did its work.
This run does not show that the work of the error step is right: the tests of the driver show that.
The environment variable GRAPHITI_SQLSERVER_FULLTEXT=exact selects the exact-term form of the full-text search.

Environment: MSSQL_SA_PASSWORD (or GRAPHITI_SQLSERVER_CONNECTION with a password). The database must exist.
"""

from __future__ import annotations

import argparse
import importlib.util
import json
import re
import sys
from datetime import timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent
spec = importlib.util.spec_from_file_location("judge_run", ROOT / "port" / "judge" / "run.py")
run = importlib.util.module_from_spec(spec)
sys.modules["judge_run"] = run
spec.loader.exec_module(run)

run.HOSTS["sqlserver"] = [
    "dotnet",
    str(ROOT / "tests/Graphiti.Net.SqlServer.Validation/bin/Debug/net10.0/Graphiti.Net.SqlServer.Validation.dll"),
]

# An error class of the Neo4j server. The SQL Server driver cannot raise it.
NEO4J_ERRORS = {"ClientError", "CypherSyntaxError", "CypherTypeError", "DatabaseError"}

# The count of steps where each check with no golden file ran.
CHECKS = {"groups": 0, "uuids": 0}

# Properties that depend on the Neo4j save path (docs/generated/db-schema.md, "Save paths that store another form").
GRAPH_ONLY_NEO4J = {
    "Entity": {"labels"},
    "RELATES_TO": {"source_node_uuid", "target_node_uuid", "source_uuid", "target_uuid", "reference_time"},
}

NAMED_UUID = re.compile(r"<uuid:[0-9a-f]{10}>|<uuid>")


def without_queries(result: object) -> object:
    if not isinstance(result, dict):
        return result
    out = dict(result)
    if isinstance(out.get("steps"), list):
        out["steps"] = [
            {k: v for k, v in step.items() if k not in ("queries", "error_text", "elapsed_ms")} if isinstance(step, dict) else step
            for step in out["steps"]
        ]
    return out


def project_graph(result: object) -> object:
    if not isinstance(result, dict) or not isinstance(result.get("graph"), dict):
        return result
    graph = result["graph"]

    def items(key: str) -> list:
        value = graph.get(key, [])
        return value.get(run.BAG, []) if isinstance(value, dict) else value

    nodes = []
    for node in items("nodes"):
        labels = node.get("labels")
        text = json.dumps(labels)
        drop = GRAPH_ONLY_NEO4J["Entity"] if '"Entity"' in text else set()
        nodes.append({"labels": labels, "props": {k: v for k, v in node.get("props", {}).items() if k not in drop}})
    edges = []
    for edge in items("edges"):
        drop = GRAPH_ONLY_NEO4J.get(edge.get("type"), set())
        edges.append({**edge, "props": {k: v for k, v in edge.get("props", {}).items() if k not in drop}})
    out = dict(result)
    out["graph"] = {"nodes": {run.BAG: nodes}, "edges": {run.BAG: edges}}
    return out


def mask_only(result: object, case: dict) -> object:
    """The noise rules of the judge without its UUID names: `normalize` of run.py up to the rename."""
    window = None
    if isinstance(result, dict) and isinstance(result.get("meta"), dict):
        meta = result["meta"]
        start, end = run._parse_iso(str(meta.get("start", ""))), run._parse_iso(str(meta.get("end", "")))
        if start and end:
            window = (start - timedelta(seconds=2), end + timedelta(seconds=2))
        result = {k: v for k, v in result.items() if k != "meta"}
    if isinstance(result, dict) and "steps" in result:
        result = run._mark_labels(result)
    return run._mark_bags(run._mask(result, window), case)


def without_save_path_attributes(value: object) -> object:
    """Removes the two attributes that only the single edge save of Neo4j stores: source_uuid and target_uuid."""
    if isinstance(value, list):
        return [without_save_path_attributes(v) for v in value]
    if isinstance(value, dict):
        out = {}
        for key, item in value.items():
            if key == "attributes" and isinstance(item, dict):
                item = {k: v for k, v in item.items() if k not in ("source_uuid", "target_uuid")}
            out[key] = without_save_path_attributes(item)
        return out
    return value


# The kinds that get an anchor, each with the fields of which the input must give one or more. An input object and
# a golden object are the same object when each content field that the input gives has the same value in the golden
# object (see `same_content`).
ANCHOR_FIELDS = {
    "EntityNode": ("name",),
    "EpisodicNode": ("name", "content"),
    "CommunityNode": ("name",),
    "SagaNode": ("name",),
    "EntityEdge": ("name", "fact"),
}

# Fields of an input object that are no content: identities, times, and vectors. A UUID has a name in the golden
# file, a time has a mask, and a vector is long.
NOT_CONTENT = re.compile(r"^(uuid|.*_uuid|.*_uuids|.*_at|.*_time|.*_embedding|entity_edges|episodes)$")


def plain(value: object) -> object:
    """The value of a case input as a golden file has it: an enum member is its value there, with no wrapper."""
    if isinstance(value, dict):
        if set(value) == {"$enum", "value"}:
            return plain(value["value"])
        return {key: plain(item) for key, item in value.items()}
    if isinstance(value, list):
        return [plain(item) for item in value]
    return value


def same_content(data: dict, fields: dict) -> bool:
    """True when each content field of the input object has the same value in the golden object.

    A golden object of a step holds the custom attributes under `attributes`. A golden node or edge of the graph at
    the end holds them among its other properties. An attribute with the value null is not stored, so it does not
    count. A field that the golden object does not have does not count.
    """
    for key, value in data.items():
        if NOT_CONTENT.match(key):
            continue
        value = plain(value)
        if key == "attributes" and isinstance(value, dict):
            stored = fields.get("attributes") if isinstance(fields.get("attributes"), dict) else fields
            for name, item in value.items():
                if item is not None and stored.get(name) != item:
                    return False
        elif key == "labels" and isinstance(value, list):
            if isinstance(fields.get("labels"), list) and not set(value) <= set(fields["labels"]):
                return False
        elif key in fields and fields[key] != value:
            return False
    return True
GRAPH_KINDS = {"Entity": "EntityNode", "Episodic": "EpisodicNode", "Community": "CommunityNode", "Saga": "SagaNode"}


def input_anchors(case: dict, golden: object) -> dict[str, str]:
    """The golden name of each fixed UUID of the case, from the input of the case and the golden file alone.

    A case of the direct layer saves objects with fixed UUIDs. The golden file has the same objects under UUID names.
    A fixed UUID gets the name of the golden object that has the content of the input object (each field that is
    not an identity, a time, or a vector, and each custom attribute), when exactly one golden name has that content
    and no other fixed UUID gets the same name. The result of the driver has no part in this,
    so a read that returns the wrong object, or the right object with the content of another one, shows as a
    difference. Two limits stay. An input object whose step fails in the golden file gives no anchor, because Neo4j
    did not store it. Two input objects with the same content in each field and each attribute give no anchor: such objects, and each
    UUID that the run makes, get their names by content and place in `align_uuids`.
    """
    golden_steps = golden.get("steps", []) if isinstance(golden, dict) else []
    wanted: list[tuple[str, dict, str]] = []

    def from_case(value: object) -> None:
        if isinstance(value, list):
            for item in value:
                from_case(item)
        elif isinstance(value, dict):
            model, data = value.get("$model"), value.get("data")
            kind = model.rsplit(":", 1)[-1] if isinstance(model, str) else None
            if kind in ANCHOR_FIELDS and isinstance(data, dict) and isinstance(data.get("uuid"), str):
                wanted.append((kind, data, data["uuid"]))
            for item in value.values():
                from_case(item)

    for index, step in enumerate(case.get("steps", [])):
        failed = index < len(golden_steps) and isinstance(golden_steps[index], dict) and golden_steps[index].get("error")
        if not failed:
            from_case(step)

    have: list[tuple[str, dict, str]] = []

    def add(kind: str | None, fields: dict, token: object) -> None:
        if kind in ANCHOR_FIELDS and isinstance(token, str) and NAMED_UUID.fullmatch(token) and token != "<uuid>":
            have.append((kind, fields, token))

    def from_golden(value: object) -> None:
        if isinstance(value, list):
            for item in value:
                from_golden(item)
        elif isinstance(value, dict):
            if isinstance(value.get("$type"), str):
                add(value["$type"], value, value.get("uuid"))
            props = value.get("props")
            if isinstance(props, dict):
                if value.get("type") == "RELATES_TO":
                    add("EntityEdge", props, props.get("uuid"))
                else:
                    labels = json.dumps(value.get("labels"))
                    for label, kind in GRAPH_KINDS.items():
                        if f'"{label}"' in labels:
                            add(kind, props, props.get("uuid"))
            for item in value.values():
                from_golden(item)

    from_golden(golden)

    pairs: dict[str, set[str]] = {}
    for kind, data, uuid in wanted:
        given = [field for field in ANCHOR_FIELDS[kind] if field in data]
        if not given:
            continue
        tokens = {token for other, fields, token in have
                  if other == kind and all(field in fields for field in given) and same_content(data, fields)}
        # An object that the case saves two times with other content has one golden name for each form.
        pairs.setdefault(uuid, set()).update(tokens if tokens else set())
    anchors = {uuid: next(iter(tokens)) for uuid, tokens in pairs.items() if len(tokens) == 1}
    counts: dict[str, int] = {}
    for token in anchors.values():
        counts[token] = counts.get(token, 0) + 1
    return {uuid: token for uuid, token in anchors.items() if counts[token] == 1}


def align_uuids(golden: object, actual: object, anchors: dict[str, str] | None = None) -> object:
    """Gives each UUID of the result a golden name: first from the anchors of the input, then by content and place."""
    raw = run.UUID_RE
    names: dict[str, str] = dict(anchors or {})
    used: set[str] = set(names.values())

    def walk(g: object, a: object, bags: bool) -> None:
        if isinstance(g, str) and isinstance(a, str):
            g_tokens, a_tokens = NAMED_UUID.findall(g), raw.findall(a)
            if g_tokens and len(g_tokens) == len(a_tokens) and NAMED_UUID.sub("#", g) == raw.sub("#", a):
                for g_token, a_token in zip(g_tokens, a_tokens):
                    if a_token not in names and g_token not in used and g_token != "<uuid>":
                        names[a_token] = g_token
                        used.add(g_token)
        elif isinstance(g, list) and isinstance(a, list):
            for g_item, a_item in zip(g, a):
                walk(g_item, a_item, bags)
        elif isinstance(g, dict) and isinstance(a, dict):
            # Two objects with a uuid of their own and with other content are other objects. A name from the place
            # of one must not go to the other.
            if isinstance(g.get("uuid"), str) and isinstance(a.get("uuid"), str) and signature(g, NAMED_UUID) != signature(a, raw):
                return
            for key, g_item in g.items():
                if key in (run.BAG, "$set") and not bags:
                    continue
                if key in a:
                    walk(g_item, a[key], bags)

    def rename(item: object) -> object:
        if isinstance(item, str):
            return raw.sub(lambda match: names.get(match.group(0), match.group(0)), item)
        if isinstance(item, list):
            return [rename(v) for v in item]
        if isinstance(item, dict):
            return {rename(k): rename(v) for k, v in item.items()}
        return item

    # First by content: an object with a `uuid` key gets the name of the one golden object with the same content.
    # This holds when a search gives the same objects in another order.
    def signature(item: object, token: re.Pattern) -> str:
        def strip(value: object) -> object:
            if isinstance(value, str):
                return token.sub("#", value)
            if isinstance(value, float):
                return "<float>"
            if isinstance(value, list):
                return [strip(v) for v in value]
            if isinstance(value, dict):
                return {strip(k): strip(v) for k, v in value.items()}
            return value

        return json.dumps(strip(item), sort_keys=True, ensure_ascii=False)

    def owners(value: object, token: re.Pattern, out: dict[str, set[str]]) -> None:
        if isinstance(value, list):
            for item in value:
                owners(item, token, out)
        elif isinstance(value, dict):
            own = value.get("uuid")
            if isinstance(own, str) and token.fullmatch(own) and own != "<uuid>":
                out.setdefault(signature(value, token), set()).add(own)
            for item in value.values():
                owners(item, token, out)

    golden_owners: dict[str, set[str]] = {}
    actual_owners: dict[str, set[str]] = {}
    owners(golden, NAMED_UUID, golden_owners)
    owners(actual, raw, actual_owners)
    for text, found in actual_owners.items():
        wanted = golden_owners.get(text, set())
        if len(found) == 1 and len(wanted) == 1:
            a_token, g_token = next(iter(found)), next(iter(wanted))
            if a_token not in names and g_token not in used:
                names[a_token] = g_token
                used.add(g_token)

    # Then by content and neighbours: an object whose content is the same as the content of other objects (an edge
    # with no text) gets its name from the names of the UUIDs that it points at.
    def own_uuid(value: dict) -> str | None:
        props = value.get("props")
        own = props.get("uuid") if isinstance(props, dict) and "type" in value else value.get("uuid")
        return own if isinstance(own, str) else None

    def linked(value: object, token: re.Pattern, known: object, out: dict[str, set[str]]) -> None:
        if isinstance(value, list):
            for item in value:
                linked(item, token, known, out)
        elif isinstance(value, dict):
            own = own_uuid(value)
            if own and token.fullmatch(own) and own != "<uuid>":
                def swap(match: re.Match) -> str:
                    found = match.group(0)
                    return "#" if found == own else known(found)

                def strip(item: object) -> object:
                    if isinstance(item, str):
                        return token.sub(swap, item)
                    if isinstance(item, float):
                        return "<float>"
                    if isinstance(item, list):
                        return [strip(v) for v in item]
                    if isinstance(item, dict):
                        return {strip(k): strip(v) for k, v in item.items()}
                    return item

                out.setdefault(json.dumps(strip(value), sort_keys=True, ensure_ascii=False), set()).add(own)
            for item in value.values():
                linked(item, token, known, out)

    golden_linked: dict[str, set[str]] = {}
    linked(golden, NAMED_UUID, lambda found: found, golden_linked)

    def link() -> None:
        for _ in range(8):
            count = len(names)
            actual_linked: dict[str, set[str]] = {}
            linked(actual, raw, lambda found: names.get(found, "?"), actual_linked)
            for text, found in actual_linked.items():
                wanted = golden_linked.get(text, set())
                if len(found) == 1 and len(wanted) == 1:
                    a_token, g_token = next(iter(found)), next(iter(wanted))
                    if a_token not in names and g_token not in used:
                        names[a_token] = g_token
                        used.add(g_token)
            if len(names) == count:
                break

    # The pass by place gives a name to an object that the first build of two builds made (the same content two
    # times). The pass by neighbours then runs again, before a list with no order gets names by place.
    link()
    golden = run._sort_bags(golden)
    walk(golden, actual, False)
    link()
    for _ in range(6):
        count = len(names)
        walk(golden, run._sort_bags(rename(actual)), True)
        link()
        if len(names) == count:
            break
    return run._sort_bags(rename(actual))


def prepare(result: object) -> object:
    return without_save_path_attributes(project_graph(without_queries(result)))


def same_items(expected: object, got: object) -> bool:
    """True when the two values hold the same objects and only the order of a list of objects differs.

    A list of numbers or of texts keeps its order, so two vectors with the same numbers in another order differ.
    """

    def sort_lists(value: object) -> object:
        if isinstance(value, list):
            items = [sort_lists(item) for item in value]
            if items and all(isinstance(item, dict) for item in items):
                return sorted(items, key=lambda item: json.dumps(item, sort_keys=True, ensure_ascii=False))
            return items
        if isinstance(value, dict):
            return {key: sort_lists(item) for key, item in value.items()}
        return value

    if not isinstance(expected, (list, dict)) or type(expected) is not type(got):
        return False
    return not run.differences(sort_lists(expected), sort_lists(got), "$")


def identity_errors(step: dict, result: dict) -> list[str]:
    """Checks of one step that need no golden file and no UUID name. They read the raw result of the host.

    A read by uuid returns only the uuids of the request. A call that names groups returns only objects of those
    groups. A step that takes a value from an earlier step (`$step`) has no fixed request, so it has no check.
    """
    out: list[str] = []
    ret = result.get("ret")
    if ret is None:
        return out
    call = str(step.get("call", ""))
    args = step.get("args") or []
    kwargs = step.get("kwargs") or {}
    values = list(args) + list(kwargs.values())

    def objects(value: object) -> list[dict]:
        found: list[dict] = []
        if isinstance(value, dict):
            found.append(value)
            for item in value.values():
                found.extend(objects(item))
        elif isinstance(value, list):
            for item in value:
                found.extend(objects(item))
        return found

    groups: set[str] = set()
    for value in values:
        if isinstance(value, str) and value.startswith("judge_"):
            groups.add(value)
        elif isinstance(value, list) and value and all(isinstance(item, str) and item.startswith("judge_") for item in value):
            groups.update(value)
    if groups:
        CHECKS["groups"] += 1
        for item in objects(ret):
            group = item.get("group_id")
            if isinstance(group, str) and group not in groups:
                out.append(f"$.ret: an object of the group {group!r}, and the call names {sorted(groups)}")
                break

    name = call.rsplit(".", 1)[-1]
    if name in ("get_by_uuid", "get_by_uuids"):
        wanted: set[str] = set()
        for value in args:
            if isinstance(value, str) and run.UUID_RE.fullmatch(value):
                wanted.add(value)
            elif isinstance(value, list) and all(isinstance(item, str) for item in value):
                wanted.update(value)
        items = ret if isinstance(ret, list) else [ret]
        if wanted:
            CHECKS["uuids"] += 1
            for item in items:
                if isinstance(item, dict) and isinstance(item.get("uuid"), str) and item["uuid"] not in wanted:
                    out.append(f"$.ret: the uuid {item['uuid']}, and the call names {sorted(wanted)}")
                    break
    return out


def compare_case(golden: object, actual: object, case: dict | None = None, raw: object = None) -> dict:
    report = {"steps": [], "graph": [], "host_error": None}
    case_steps = case.get("steps", []) if isinstance(case, dict) else []
    raw_steps = raw.get("steps", []) if isinstance(raw, dict) else []
    if isinstance(actual, dict) and "host_error" in actual:
        report["host_error"] = actual["host_error"]
        return report
    golden_steps = golden.get("steps", []) if isinstance(golden, dict) else []
    actual_steps = actual.get("steps", []) if isinstance(actual, dict) else []
    for index, expected in enumerate(golden_steps):
        got = actual_steps[index] if index < len(actual_steps) else {}
        entry = {"index": index, "call": expected.get("call"), "same": True, "kind": "same", "diff": []}
        if expected.get("error") in NEO4J_ERRORS and not got.get("error"):
            entry.update(same=False, kind="neo4j_error", diff=[f"golden error {expected.get('error')}, actual a return value"])
        elif expected.get("error") in NEO4J_ERRORS:
            # The driver also failed, with its own error. That is a difference to read, not the Neo4j-only case.
            entry.update(same=False, kind="error", diff=[f"golden error {expected.get('error')}, actual error {got.get('error')}"])
        else:
            for key in ("error", "ret", "llm", "embed", "rerank"):
                diffs = run.differences(expected.get(key), got.get(key), "$." + key)
                if diffs:
                    entry["same"] = False
                    entry["diff"].extend(diffs[:4])
            if not entry["same"]:
                keys = {d.split(":")[0].split(".")[1].split("[")[0] for d in entry["diff"]}
                entry["kind"] = "error" if "error" in keys else "ret" if keys == {"ret"} else "model_calls"
                if entry["kind"] == "ret" and same_items(expected.get("ret"), got.get("ret")):
                    entry["kind"] = "order"
        # A Neo4j-only error leaves the golden graph in another state, so a later difference of the case can follow
        # from it. The script does not prove the cause: a person reads these steps. A step that reads no stored
        # data (the text of a query) never gets this label.
        # A step where the driver ends with an error that the golden step does not have keeps the label "error",
        # whatever the name of the error is: the name does not tell the cause. A person reads each such step.
        reads_data = not str(expected.get("call", "")).endswith("build_fulltext_query")
        own_error = bool(got.get("error")) and got.get("error") != expected.get("error")
        if (reads_data and not own_error and entry["kind"] in ("error", "ret", "order")
                and any(step["kind"] == "neo4j_error" for step in report["steps"])):
            entry["kind"] = "after_neo4j_error"
        # The checks with no golden file come last and win over each other label.
        if index < len(case_steps) and index < len(raw_steps) and isinstance(raw_steps[index], dict):
            wrong = identity_errors(case_steps[index], raw_steps[index])
            if wrong:
                entry.update(same=False, kind="identity", diff=wrong + entry["diff"])
        report["steps"].append(entry)
    golden_graph = golden.get("graph") if isinstance(golden, dict) else None
    actual_graph = actual.get("graph") if isinstance(actual, dict) else None
    report["graph"] = run.differences(golden_graph, actual_graph, "$.graph")[:8]
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--filter")
    parser.add_argument("--verbose", action="store_true")
    parser.add_argument("--out")
    parser.add_argument("--dump", help="a folder for the two compared documents of each case")
    parser.add_argument(
        "--skip-neo4j-errors", action="store_true",
        help="do not run a step whose golden result is an error of the Neo4j server. The step did nothing on Neo4j, "
             "so the later steps of the case then start from the state that the golden file has.")
    args = parser.parse_args()

    cases = run.load_cases("flow", args.filter)
    golden = run.load_golden()
    rows = []
    anchored = 0
    fulltext_times: list[float] = []
    totals = {"same": 0, "identity": 0, "neo4j_error": 0, "after_neo4j_error": 0, "order": 0, "error": 0, "ret": 0, "model_calls": 0}
    host = None
    try:
        for entry in cases:
            case = entry["case"]
            # A fresh process for each case, as the judge does for a flow case: a public search writes its limit
            # into a shared recipe object (upstream defect U8), and that state must not reach the next case.
            if host is not None:
                host.close()
            host = run.Host("sqlserver", False)
            sent = case
            if args.skip_neo4j_errors:
                golden_steps = golden[case["id"]].get("steps", []) if isinstance(golden[case["id"]], dict) else []
                steps = []
                for index, step in enumerate(case.get("steps", [])):
                    failed = index < len(golden_steps) and golden_steps[index].get("error") in NEO4J_ERRORS
                    # The schema call changes nothing after the first step, so it stands in for the step.
                    steps.append({"call": "build_indices_and_constraints"} if failed else step)
                sent = {**case, "steps": steps}
            raw = host.ask(sent)
            expected = run._sort_bags(prepare(golden[case["id"]]))
            anchors = input_anchors(case, expected)
            anchored += len(anchors)
            if isinstance(raw, dict):
                for index, step in enumerate(raw.get("steps", [])):
                    if isinstance(step, dict) and "fulltext_search" in str(step.get("call")) and "elapsed_ms" in step:
                        fulltext_times.append(step["elapsed_ms"])
            actual = align_uuids(expected, prepare(mask_only(raw, case)), anchors) if "host_error" not in raw else raw
            report = compare_case(expected, actual, case, raw)
            if args.dump:
                folder = Path(args.dump)
                folder.mkdir(parents=True, exist_ok=True)
                (folder / (case["id"] + ".golden.json")).write_text(json.dumps(expected, indent=1, ensure_ascii=False))
                (folder / (case["id"] + ".actual.json")).write_text(json.dumps(actual, indent=1, ensure_ascii=False))
            texts = {}
            if isinstance(raw, dict):
                for index, step in enumerate(raw.get("steps", [])):
                    if isinstance(step, dict) and step.get("error_text"):
                        texts[index] = step["error_text"]
            counts = {key: 0 for key in totals}
            for step in report["steps"]:
                counts[step["kind"]] += 1
                totals[step["kind"]] += 1
            rows.append({"id": case["id"], "counts": counts, "graph_same": not report["graph"], "report": report, "error_texts": texts})
            line = (f"{case['id']:48s} steps={len(report['steps']):3d} same={counts['same']:3d} neo4j_error={counts['neo4j_error']:2d} after={counts['after_neo4j_error']:2d} "
                    f"order={counts['order']:2d} error={counts['error']:2d} ret={counts['ret']:2d} model_calls={counts['model_calls']:2d} "
                    f"graph={'same' if not report['graph'] else 'DIFF'}{' HOST_ERROR ' + str(report['host_error']) if report['host_error'] else ''}")
            print(line, flush=True)
            if args.verbose:
                for step in report["steps"]:
                    if not step["same"]:
                        print(f"    step {step['index']} {step['call']} [{step['kind']}] {texts.get(step['index'], '')[:200]}")
                        for diff in step["diff"][:3]:
                            print("       " + diff[:260])
                for diff in report["graph"][:4]:
                    print("    graph " + diff[:260])
    finally:
        if host is not None:
            host.close()

    steps = sum(totals.values())
    print()
    print(f"cases={len(rows)} steps={steps} same={totals['same']} identity={totals['identity']} neo4j_error={totals['neo4j_error']} after_neo4j_error={totals['after_neo4j_error']} "
          f"order={totals['order']} error={totals['error']} ret={totals['ret']} model_calls={totals['model_calls']} "
          f"graphs_same={sum(1 for row in rows if row['graph_same'])}")
    times = sorted(fulltext_times)
    timing = {"count": len(times), "median_ms": times[len(times) // 2] if times else None, "max_ms": times[-1] if times else None}
    print(f"anchored_uuids={anchored} fulltext_search_steps={timing['count']} median_ms={timing['median_ms']} max_ms={timing['max_ms']}")
    print(f"checked_group_steps={CHECKS['groups']} checked_uuid_steps={CHECKS['uuids']}")
    if args.out:
        Path(args.out).parent.mkdir(parents=True, exist_ok=True)
        Path(args.out).write_text(json.dumps(
            {"totals": totals, "anchored_uuids": anchored, "checks": CHECKS, "fulltext_search_ms": timing, "cases": rows}, indent=1, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
