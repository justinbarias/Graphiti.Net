"use client";

import { useEffect, useId, useMemo, useRef } from "react";
import { DefaultSpeaker, speakerOf, trimSpaces, useDisplayName } from "./providers";
import { parseResult, plainResult } from "./result";
import { eventsOf, NoResultText, noteStateOf, useStore, type NoteState } from "./store";
import { showResult } from "./tool-call";

type Props = {
  toolCallId: string;
  status: "inProgress" | "executing" | "complete";
  form: string;
  content: string;
};

/** The text of a declined write. The tool does not run after Cancel, so the page has this text and not the server. */
export const DeclinedText = "The user declined. Nothing was saved.";

/** The text of a write that the reader approved and that ended with no result and no error. */
export const NoAnswerText = NoResultText;

/** The end of a write that did not give the result of a saved note. */
export type WriteEnd = {
  text: string;
  /**
   * True if the page does not know that the graph has no part of the note. A result text of the tool that refuses the
   * write is a known end: nothing was saved. A run that failed after the answer of the reader is not, because the
   * server can have written the note before the error. The same holds for a write that failed after it started.
   */
  unknown: boolean;
};

/** Reads the end of a write from the error of its run, or from the result text of the tool. */
export function writeEnd(failure: string | undefined, result: string | undefined): WriteEnd {
  if (failure !== undefined) {
    return failure === NoAnswerText
      ? { text: NoAnswerText, unknown: true }
      : { text: `The run failed before the page got a result: ${failure} The page does not know that the note is saved. Ask the agent to search your notes.`, unknown: true };
  }

  const text = plainResult(result) || NoAnswerText;
  return { text, unknown: text === NoAnswerText || text.startsWith("The write failed") };
}

function count(n: number, one: string, many: string): string {
  return `${n} ${n === 1 ? one : many}`;
}

/**
 * One call of the tool remember in the conversation. The server stops the run before the write. The row then shows the
 * note as the graph will store it, and the reader answers with Save or Cancel. After the answer, the row is a tool call
 * as each other: its state, and the result area shows what the graph extracted.
 */
export function NoteRow({ toolCallId, status, form, content: proposed }: Props) {
  const store = useStore();
  const { report, select, selectedId, events, results, failures, decide, pending, decisions } = store;
  // The server stores the words with no white space at the two ends, so the row shows them in that form.
  const content = proposed.trim();
  const { name, setName } = useDisplayName();
  const text = results[toolCallId];
  // CopilotKit keeps the answer of the reader as the result of the call. The real result is the event of the server.
  const shown = text !== undefined ? "complete" : status === "inProgress" ? "inProgress" : "executing";
  useEffect(() => {
    report({ id: toolCallId, tool: "remember", status: shown, query: content, form, result: text });
  }, [report, toolCallId, shown, content, form, text]);

  const state: NoteState = noteStateOf(store, toolCallId);
  const saved = useMemo(() => (state === "saved" ? parseResult(text, "remember") : null), [state, text]);
  const message = form === "message";
  const speaker = speakerOf(name);
  const seen = eventsOf(events, { id: toolCallId, tool: "remember", status: shown, query: content, form, result: text });

  // The answer of the reader replaces the two buttons with the row of the call. The focus goes to that row.
  const row = useRef<HTMLButtonElement>(null);
  const answered = useRef(false);
  useEffect(() => {
    if (answered.current && state !== "waits") {
      answered.current = false;
      row.current?.focus();
    }
  }, [state]);

  const nameId = useId();
  const hintId = useId();
  const words = saved?.sections[0]?.text ?? (message ? `${speaker}: ${content}` : content);
  const end = state === "failed" ? writeEnd(failures[toolCallId], text) : null;
  const error = end?.text ?? "";
  // The page sends the answers of one reply of the agent together, so a saved note waits for the other answer.
  const othersWait = Object.keys(pending).some((id) => id !== toolCallId && decisions[id] === undefined);
  const stateText =
    state === "waits"
      ? "Waits for your answer"
      : state === "saving"
        ? othersWait
          ? "Waits for your other answer"
          : "The write runs"
        : state === "saved"
          ? `${count(saved?.entities.length ?? 0, "entity", "entities")}, ${count(saved?.facts.length ?? 0, "fact", "facts")}`
          : state === "declined"
            ? "Declined"
            : state === "failed"
              ? end?.unknown
                ? "No result"
                : "Not saved"
              : seen.end
                ? "The note is ready"
                : "The arguments arrive";
  const spoken =
    state === "waits"
      ? "The agent proposes to save a note. Answer with Save or Cancel."
      : state === "saving"
        ? `${stateText}.`
        : state === "saved"
          ? `The note is saved: ${stateText}.`
          : state === "declined"
            ? DeclinedText
            : state === "failed"
              ? end?.unknown
                ? error
                : `The note is not saved. ${error}`
              : "";

  return (
    <div className="memo-slot">
      <span className="spoken" role="status">
        {spoken}
      </span>
      {state === "waits" ? (
        <div className="call memo" data-status="waits" role="group" aria-label="A note that waits for your answer">
          <span className="call-name">
            remember
            <span className="call-state">{stateText}</span>
          </span>
          <span className="memo-kind">{message ? "Your words, as the graph will store them" : "A note of the agent, as the graph will store it"}</span>
          <div className="memo-words" tabIndex={0} role="group" aria-label="The words of the note">
            {message && (
              <>
                <label className="spoken" htmlFor={nameId}>
                  Your name, the speaker of the note
                </label>
                <input
                  id={nameId}
                  className="memo-speaker"
                  value={name}
                  placeholder={DefaultSpeaker}
                  // The rule counts characters, and this limit counts code units: a letter can have two.
                  maxLength={80}
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={hintId}
                  onChange={(event) => setName(event.target.value)}
                />
                <span aria-hidden="true">: </span>
              </>
            )}
            {content}
          </div>
          {message && (
            <span className="memo-hint" id={hintId}>
              {trimSpaces(name) !== "" && speaker === DefaultSpeaker && trimSpaces(name) !== DefaultSpeaker
                ? "A name has at most 40 letters, digits, spaces, and the marks . - ' only. The note will say User."
                : "The field is your name. The browser keeps it for the next note."}
            </span>
          )}
          <span className="memo-actions">
            <button
              type="button"
              className="memo-save"
              onClick={() => {
                answered.current = true;
                decide(toolCallId, "save");
              }}
            >
              Save
            </button>
            <button
              type="button"
              className="memo-cancel"
              onClick={() => {
                answered.current = true;
                decide(toolCallId, "cancel");
              }}
            >
              Cancel
            </button>
          </span>
        </div>
      ) : (
        <button
          ref={row}
          type="button"
          className="call"
          data-status={state === "saving" || state === "writing" ? "running" : state}
          aria-pressed={selectedId === toolCallId}
          onClick={() => {
            select(toolCallId);
            showResult();
          }}
        >
          <span className="call-name">
            remember
            <span className="call-state">{stateText}</span>
          </span>
          <span className="call-query">{words || "…"}</span>
          {state === "declined" && <span className="call-end">{DeclinedText}</span>}
          {state === "failed" && <span className="call-end">{error}</span>}
        </button>
      )}
    </div>
  );
}
