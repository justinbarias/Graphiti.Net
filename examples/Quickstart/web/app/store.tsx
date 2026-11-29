"use client";

import { createContext, useCallback, useContext, useMemo, useRef, useState } from "react";
import { linesOf, parseResult, type Section } from "./result";

/** One call of the tool search_legislation, as the AG-UI events of the agent show it so far. */
export type ToolCall = {
  id: string;
  /** inProgress: the call started and its arguments arrive. executing: the arguments are complete. complete: the result arrived. */
  status: "inProgress" | "executing" | "complete";
  query: string;
  result: string | undefined;
};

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
};

const StoreContext = createContext<Store | null>(null);

export function StoreProvider({ children }: { children: React.ReactNode }) {
  const [calls, setCalls] = useState<ToolCall[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [hover, setHover] = useState<Focus>(null);
  const [pinned, setPinned] = useState<Focus>(null);
  const [events, setEvents] = useState<Record<string, CallEvents>>({});

  const [cited, setCited] = useState<Cited | null>(null);
  // The footnote link that the reader used, so that the section text can lead back to it.
  const origin = useRef<HTMLElement | null>(null);

  const citations = useMemo(() => {
    const index = new Map<string, Citation>();
    // Two sections with the same reference: the page cannot know which one an answer cites, so it makes no link.
    const ambiguous = new Set<string>();
    for (const call of calls) {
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
      if (old.status === call.status && old.query === call.query && old.result === call.result) {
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

  const togglePin = useCallback((focus: Focus) => {
    // Another selection of the reader replaces the footnote.
    setCited(null);
    setPinned((before) => (before && focus && before.kind === focus.kind && before.id === focus.id ? null : focus));
  }, []);

  const store = useMemo(
    () => ({ citations, cited, cite, backToAnswer, calls, selectedId, events, report, mark, select, hover, pinned, setHover, togglePin }),
    [citations, cited, cite, backToAnswer, calls, selectedId, events, report, mark, select, hover, pinned, togglePin],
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
