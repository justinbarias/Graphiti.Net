"use client";

import { createContext, useCallback, useContext, useMemo, useRef, useState } from "react";
import { linesOf, parseResult, type Section, type ToolName } from "./result";

/** One call of a tool of the agent, as the AG-UI events of the agent show it so far. */
export type ToolCall = {
  id: string;
  tool: ToolName;
  /** inProgress: the call started and its arguments arrive. executing: the arguments are complete. complete: the result arrived. */
  status: "inProgress" | "executing" | "complete";
  /** The query of a search, the words of a note, or the reference of a note to remove. */
  query: string;
  /** Only for remember: message or text. */
  form?: string;
  result: string | undefined;
};

/** A write that waits for the reader: the two answers that resume the run of the agent. */
export type Pending = { save: () => void; cancel: () => void };

/** The answer of the reader to a write. */
export type Decision = "save" | "cancel";

/**
 * The state of a call of remember or of forget_note. writing: the arguments arrive, or the run stopped with no
 * question. waits: the page asks the reader. saving: the reader said yes, and the write or the removal runs. saved,
 * declined, failed: the end states.
 */
export type NoteState = "writing" | "waits" | "saving" | "saved" | "declined" | "failed";

/** The text of a write that the reader approved and that ended with no result and no error. */
export const NoResultText = "The server gave no result for this write, so the page does not know that the note is saved. Ask the agent to search your notes.";

/** The same for a removal. */
export const NoRemovalText = "The server gave no result for this removal, so the page does not know that the note is gone. Ask the agent to search your notes.";

/** The AG-UI events of a tool call that the page received so far. */
export type CallEvents = { start: boolean; args: boolean; end: boolean; result: boolean };
export type CallEvent = keyof CallEvents;

/** What the reader points at. The graph, the table, and the section texts show only the facts of this focus. */
export type Focus = { kind: "line"; id: string } | { kind: "fact"; id: string } | null;

/** A section that an answer can cite: the section, and the calls of the conversation whose results have its text. */
export type Citation = { section: Section; callIds: string[] };

/** The footnote that the reader opened: its section, its number in the answer, and the tool call that shows it. */
export type Cited = { ref: string; number: number; callId: string };

type Store = {
  /** Each section text of each result of the conversation, by its reference. */
  citations: ReadonlyMap<string, Citation>;
  cited: Cited | null;
  cite: (ref: string, number: number, origin: HTMLElement) => void;
  backToAnswer: () => void;
  calls: ToolCall[];
  selectedId: string | null;
  events: Record<string, CallEvents>;
  report: (call: ToolCall) => void;
  mark: (id: string, event: CallEvent) => void;
  select: (id: string) => void;
  hover: Focus;
  pinned: Focus;
  setHover: (focus: Focus) => void;
  togglePin: (focus: Focus) => void;
  /** The writes that wait for the reader, by the id of their tool call. */
  pending: Record<string, Pending>;
  decisions: Record<string, Decision>;
  /** The result text of each call from the event TOOL_CALL_RESULT of the server. */
  results: Record<string, string>;
  /** The error text of each write whose run failed. */
  failures: Record<string, string>;
  offer: (id: string, pending: Pending | null) => void;
  decide: (id: string, decision: Decision) => void;
  keep: (id: string, text: string) => void;
  fail: (message: string) => void;
  settle: () => void;
};

const StoreContext = createContext<Store | null>(null);

export function StoreProvider({ children }: { children: React.ReactNode }) {
  const [calls, setCalls] = useState<ToolCall[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [hover, setHover] = useState<Focus>(null);
  const [pinned, setPinned] = useState<Focus>(null);
  const [events, setEvents] = useState<Record<string, CallEvents>>({});

  const [pending, setPending] = useState<Record<string, Pending>>({});
  const [decisions, setDecisions] = useState<Record<string, Decision>>({});
  const [results, setResults] = useState<Record<string, string>>({});
  const [failures, setFailures] = useState<Record<string, string>>({});
  // The same values for the callbacks of the agent, which do not render.
  const pendingNow = useRef(pending);
  const decisionsNow = useRef(decisions);
  const resultsNow = useRef(results);
  pendingNow.current = pending;
  decisionsNow.current = decisions;
  resultsNow.current = results;

  const [cited, setCited] = useState<Cited | null>(null);
  // The footnote link that the reader used, so that the section text can lead back to it.
  const origin = useRef<HTMLElement | null>(null);

  const citations = useMemo(() => {
    const index = new Map<string, Citation>();
    // Two sections with the same reference: the page cannot know which one an answer cites, so it makes no link.
    const ambiguous = new Set<string>();
    // An answer cites only the law. A note has no footnote.
    for (const call of calls.filter((c) => c.tool === "search_legislation")) {
      const result = call.status === "complete" ? parseResult(call.result) : null;
      for (const section of result?.sections ?? []) {
        const known = index.get(section.ref);
        if (known) {
          known.callIds.push(call.id);
          if (known.section.section_id !== section.section_id || known.section.text !== section.text) {
            ambiguous.add(section.ref);
          }
        } else {
          index.set(section.ref, { section, callIds: [call.id] });
        }
      }
    }

    ambiguous.forEach((ref) => index.delete(ref));
    return index;
  }, [calls]);

  const mark = useCallback((id: string, event: CallEvent) => {
    setEvents((before) => {
      const old = before[id] ?? { start: false, args: false, end: false, result: false };
      return old[event] ? before : { ...before, [id]: { ...old, [event]: true } };
    });
  }, []);

  const known = useRef(new Set<string>());
  const report = useCallback((call: ToolCall) => {
    if (!known.current.has(call.id)) {
      // A new call takes the result area, so that the reader sees the events as they arrive.
      known.current.add(call.id);
      setSelectedId(call.id);
      setPinned(null);
      setHover(null);
      setCited(null);
    }

    setCalls((before) => {
      const at = before.findIndex((c) => c.id === call.id);
      if (at < 0) {
        return [...before, call];
      }

      const old = before[at];
      if (old.status === call.status && old.query === call.query && old.result === call.result && old.form === call.form) {
        return before;
      }

      return before.map((c, i) => (i === at ? call : c));
    });
  }, []);

  const select = useCallback((id: string) => {
    setSelectedId(id);
    setPinned(null);
    setHover(null);
    setCited(null);
  }, []);

  const cite = useCallback(
    (ref: string, number: number, from: HTMLElement) => {
      const citation = citations.get(ref);
      if (!citation) {
        return;
      }

      // The shown call stays if its result has the section. An old answer can cite an old call, and that call then shows.
      const callId = selectedId !== null && citation.callIds.includes(selectedId) ? selectedId : citation.callIds[0];
      const result = parseResult(calls.find((c) => c.id === callId)?.result);
      const id = citation.section.section_id;
      origin.current = from;
      setSelectedId(callId);
      setHover(null);
      // The facts of the section light up with it. A section that the search found by its text states no fact.
      setPinned(result && linesOf(result).includes(id) ? { kind: "line", id } : null);
      setCited({ ref, number, callId });
    },
    [calls, citations, selectedId],
  );

  const backToAnswer = useCallback(() => {
    if (origin.current?.isConnected) {
      origin.current.scrollIntoView({ block: "center" });
      origin.current.focus({ preventScroll: true });
    }
  }, []);

  const offer = useCallback((id: string, next: Pending | null) => {
    setPending((before) => {
      if (next) {
        return { ...before, [id]: next };
      }

      if (!(id in before)) {
        return before;
      }

      const { [id]: _gone, ...rest } = before;
      return rest;
    });
  }, []);

  const decide = useCallback((id: string, decision: Decision) => {
    const answer = pendingNow.current[id];
    if (!answer || decisionsNow.current[id]) {
      return;
    }

    decisionsNow.current = { ...decisionsNow.current, [id]: decision };
    setDecisions((before) => ({ ...before, [id]: decision }));
    if (decision === "save") {
      answer.save();
    } else {
      answer.cancel();
    }
  }, []);

  const keep = useCallback((id: string, text: string) => {
    // The callbacks of the agent read this value before the next render, so it changes here too.
    resultsNow.current = { ...resultsNow.current, [id]: text };
    setResults((before) => (before[id] === text ? before : { ...before, [id]: text }));
  }, []);

  // A run of the agent failed. Each write that the reader approved and that has no result failed with it.
  const fail = useCallback((message: string) => {
    const open = Object.keys(decisionsNow.current).filter((id) => decisionsNow.current[id] === "save" && resultsNow.current[id] === undefined);
    if (open.length > 0) {
      setFailures((before) => ({ ...Object.fromEntries(open.map((id) => [id, message])), ...before }));
    }
  }, []);

  // A run ended. An approved write with no result and no error then has an unknown end: the page does not know that
  // the note is in the graph. The row says so, and it does not stay in the state of a running write.
  const settle = useCallback(() => fail(NoResultText), [fail]);

  const togglePin = useCallback((focus: Focus) => {
    // Another selection of the reader replaces the footnote.
    setCited(null);
    setPinned((before) => (before && focus && before.kind === focus.kind && before.id === focus.id ? null : focus));
  }, []);

  const store = useMemo(
    () => ({
      citations, cited, cite, backToAnswer, calls, selectedId, events, report, mark, select, hover, pinned, setHover, togglePin,
      pending, decisions, results, failures, offer, decide, keep, fail, settle,
    }),
    [
      citations, cited, cite, backToAnswer, calls, selectedId, events, report, mark, select, hover, pinned, togglePin,
      pending, decisions, results, failures, offer, decide, keep, fail, settle,
    ],
  );
  return <StoreContext.Provider value={store}>{children}</StoreContext.Provider>;
}

export function useStore(): Store {
  const store = useContext(StoreContext);
  if (!store) {
    throw new Error("useStore needs a StoreProvider above it.");
  }

  return store;
}

/**
 * The events of one call. The page records the AG-UI events of the agent as they arrive. The status of the renderer
 * fills the gaps: a call that the renderer shows has started, and a call with a result has all four events.
 */
export function eventsOf(events: Record<string, CallEvents>, call: ToolCall): CallEvents {
  const seen = events[call.id] ?? { start: false, args: false, end: false, result: false };
  const result = seen.result || call.status === "complete";
  const end = result || seen.end || call.status === "executing";
  return { start: true, args: end || seen.args || call.query !== "", end, result };
}

/** What the results of the conversation say about a note, at the time of a call that proposes to remove it. */
export type NoteView = {
  /** The note as the last result shows it. Null if no result has it. */
  note: Section | null;
  /** True if a removal of this conversation took the note away after the last result that shows it. */
  gone: boolean;
  /** True if two results show different words for the reference. The page then does not know which note it names. */
  conflict: boolean;
};

/**
 * Reads the results of the conversation in their order, up to the call with this id: each note of a search of the
 * notes, each saved note, and each removal. The last word is the one that counts. A note that a result shows after a
 * removal is in the graph again, and a reference is not an identity for ever: it is the first eight digits of a UUID.
 */
export function noteView(calls: ToolCall[], ref: string, id: string): NoteView {
  const view: NoteView = { note: null, gone: false, conflict: false };
  for (const call of calls) {
    if (call.id === id) {
      break;
    }

    if (call.status !== "complete" || call.tool === "search_legislation") {
      continue;
    }

    const section = parseResult(call.result, call.tool)?.sections.find((s) => s.ref === ref);
    if (!section) {
      continue;
    }

    if (call.tool === "forget_note") {
      view.gone = true;
    } else {
      view.conflict ||= view.note !== null && view.note.text !== section.text;
      view.note = section;
      view.gone = false;
    }
  }

  return view;
}

/** True if the reader can read the words of the note on the page, so that the page can offer its removal. */
export function readable(view: NoteView): view is NoteView & { note: Section } {
  return view.note !== null && !view.gone && !view.conflict;
}

/**
 * The state of a call of remember or of forget_note, from the answer of the reader and the events of the server. The
 * states have the names of a write: saving is a removal that runs, and saved is a removal that happened.
 */
export function noteStateOf(
  store: Pick<Store, "pending" | "decisions" | "results" | "failures">,
  id: string,
  tool: "remember" | "forget_note" = "remember",
): NoteState {
  if (store.decisions[id] === "cancel") {
    return "declined";
  }

  if (store.failures[id] !== undefined) {
    return "failed";
  }

  const text = store.results[id];
  if (text !== undefined) {
    // A result that is not a note is an error text of the server: the write was refused, or it failed.
    return parseResult(text, tool) ? "saved" : "failed";
  }

  if (store.decisions[id] === "save") {
    return "saving";
  }

  return store.pending[id] ? "waits" : "writing";
}
