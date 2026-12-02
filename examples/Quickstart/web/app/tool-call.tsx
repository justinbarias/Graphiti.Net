"use client";

import { useEffect, useMemo } from "react";
import { parseResult } from "./result";
import { eventsOf, useStore } from "./store";

type Props = {
  tool: "search_legislation" | "search_notes";
  toolCallId: string;
  status: "inProgress" | "executing" | "complete";
  query: string;
  result: string | undefined;
};

function count(n: number, one: string, many: string): string {
  return `${n} ${n === 1 ? one : many}`;
}

/**
 * One search in the conversation: of the law, or of the notes. CopilotKit draws it again for each AG-UI event of the
 * call: the start, each part of the arguments, and the result. The row reports each state to the store, and the result
 * area shows the selected call.
 */
export function ToolCallRow({ tool, toolCallId, status, query, result }: Props) {
  const { report, select, selectedId, events } = useStore();
  useEffect(() => {
    report({ id: toolCallId, tool, status, query, result });
  }, [report, tool, toolCallId, status, query, result]);

  const parsed = useMemo(() => (status === "complete" ? parseResult(result, tool) : null), [status, result, tool]);
  const selected = selectedId === toolCallId;
  const seen = eventsOf(events, { id: toolCallId, tool, status, query, result });
  const state = !seen.end
    ? "The arguments arrive"
    : !seen.result
      ? "The search runs"
      : parsed
        ? `${count(parsed.facts.length, "fact", "facts")}, ${tool === "search_notes" ? count(parsed.sections.length, "note", "notes") : count(parsed.sections.length, "section", "sections")}`
        : "The page cannot read the result";

  return (
    <button
      type="button"
      className="call"
      data-status={seen.result ? "complete" : "running"}
      aria-pressed={selected}
      onClick={() => {
        select(toolCallId);
        showResult();
      }}
    >
      <span className="call-name">
        {tool}
        <span className="call-state">{state}</span>
      </span>
      <span className="call-query">{query || "…"}</span>
    </button>
  );
}

/** On a narrow screen the result area is below the conversation, so a selection scrolls to it and moves the focus. */
export function showResult() {
  if (window.matchMedia("(max-width: 899px)").matches) {
    const area = document.getElementById("result");
    area?.scrollIntoView({ block: "start" });
    area?.focus({ preventScroll: true });
  }
}
