"use client";

import { useEffect, useMemo, useRef } from "react";
import { factsRemoved, noteRef, parseResult, plainResult } from "./result";
import { eventsOf, NoRemovalText, NoResultText, noteStateOf, noteView, readable, useStore, type NoteState } from "./store";
import { showResult } from "./tool-call";

type Props = {
  toolCallId: string;
  status: "inProgress" | "executing" | "complete";
  noteRef: string;
};

/** The text of a declined removal. The tool does not run after Cancel, so the page has this text and not the server. */
export const KeptText = "The user declined. Nothing was removed.";

/** The words of the state of a removal that happened: the count of the facts that it deleted with the note. */
export function removedText(count: number | null): string {
  return count === null ? "The note is removed" : count === 0 ? "No fact removed with it" : `${count} ${count === 1 ? "fact" : "facts"} removed with it`;
}

/** The end of a removal that did not give the result of a removed note. */
export type RemovalEnd = {
  text: string;
  /**
   * True if the page does not know that the note is still in the graph. A result text of the tool that refuses the
   * removal is a known end: nothing was removed. A run that failed after the answer of the reader is not, because the
   * server can have removed the note before the error. The same holds for a removal that failed after it started.
   */
  unknown: boolean;
};

/** Reads the end of a removal from the error of its run, or from the result text of the tool. */
export function removalEnd(failure: string | undefined, result: string | undefined): RemovalEnd {
  if (failure !== undefined) {
    return failure === NoResultText || failure === NoRemovalText
      ? { text: NoRemovalText, unknown: true }
      : { text: `The run failed before the page got a result: ${failure} The page does not know that the note is still in the graph. Ask the agent to search your notes.`, unknown: true };
  }

  const text = plainResult(result) || NoRemovalText;
  return { text, unknown: text === NoRemovalText || text.startsWith("The removal failed") };
}

/**
 * One call of the tool forget_note in the conversation. The server stops the run before the removal. The row then
 * shows the note that the reference names, as a result of this conversation shows it, and the reader answers with
 * Remove or Cancel. If no result of the conversation has the note, the reader cannot read what the removal takes away,
 * and the row has only Cancel.
 */
export function ForgetRow({ toolCallId, status, noteRef: proposed }: Props) {
  const store = useStore();
  const { report, select, selectedId, events, calls, results, failures, decide, pending, decisions } = store;
  const ref = noteRef(proposed);
  const text = results[toolCallId];
  // CopilotKit keeps the answer of the reader as the result of the call. The real result is the event of the server.
  const shown = text !== undefined ? "complete" : status === "inProgress" ? "inProgress" : "executing";
  useEffect(() => {
    report({ id: toolCallId, tool: "forget_note", status: shown, query: ref, result: text });
  }, [report, toolCallId, shown, ref, text]);

  const state: NoteState = noteStateOf(store, toolCallId, "forget_note");
  const removed = useMemo(() => (state === "saved" ? (parseResult(text, "forget_note")?.sections[0] ?? null) : null), [state, text]);
  const view = useMemo(() => noteView(calls, ref, toolCallId), [calls, ref, toolCallId]);
  const note = removed ?? view.note;
  const seen = eventsOf(events, { id: toolCallId, tool: "forget_note", status: shown, query: ref, result: text });

  // The answer of the reader replaces the buttons with the row of the call. The focus goes to that row.
  const row = useRef<HTMLButtonElement>(null);
  const answered = useRef(false);
  useEffect(() => {
    if (answered.current && state !== "waits") {
      answered.current = false;
      row.current?.focus();
    }
  }, [state]);

  // The reader can say yes only to a note whose words are on the screen, and that this conversation did not remove.
  const end = state === "failed" ? removalEnd(failures[toolCallId], text) : null;
  const error = end?.text ?? "";
  // The page sends the answers of one reply of the agent together, so a removal waits for the other answer.
  const othersWait = Object.keys(pending).some((id) => id !== toolCallId && decisions[id] === undefined);
  const stateText =
    state === "waits"
      ? "Waits for your answer"
      : state === "saving"
        ? othersWait
          ? "Waits for your other answer"
          : "The removal runs"
        : state === "saved"
          ? removedText(factsRemoved(text))
          : state === "declined"
            ? "Declined"
            : state === "failed"
              ? end?.unknown
                ? "No result"
                : "Not removed"
              : seen.end
                ? "The reference is ready"
                : "The arguments arrive";
  const spoken =
    state === "waits"
      ? readable(view)
        ? "The agent proposes to remove a note. Answer with Remove or Cancel."
        : "The agent proposes to remove a note that this page cannot show. Answer with Cancel."
      : state === "saving"
        ? `${stateText}.`
        : state === "saved"
          ? `The note is removed. ${removedText(factsRemoved(text))}.`
          : state === "declined"
            ? KeptText
            : state === "failed"
              ? end?.unknown
                ? error
                : `The note is not removed. ${error}`
              : "";

  const answer = (decision: "save" | "cancel") => {
    answered.current = true;
    decide(toolCallId, decision);
  };

  return (
    <div className="memo-slot">
      <span className="spoken" role="status">
        {spoken}
      </span>
      {state === "waits" ? (
        <div className="call memo" data-status="waits" role="group" aria-label="A removal that waits for your answer">
          <span className="call-name">
            forget_note
            <span className="call-state">{stateText}</span>
          </span>
          {readable(view) ? (
            <>
              <span className="memo-kind">The graph will remove this note: {view.note.section_id}</span>
              <div className="memo-words" tabIndex={0} role="group" aria-label="The words of the note">
                {view.note.text}
              </div>
              <span className="memo-hint">The removal also deletes each fact that only this note states. The page cannot undo it.</span>
            </>
          ) : (
            <>
              <span className="memo-kind">{view.gone ? "This conversation removed this note before" : "The page cannot show this note"}</span>
              <div className="memo-words">
                {view.gone
                  ? `An earlier removal of this conversation took the note ${ref || "with no reference"} away.`
                  : view.conflict
                    ? `Two results of this conversation show different words for the reference ${ref}.`
                    : `No result of this conversation has a note with the reference ${ref || "(empty)"}.`}
              </div>
              <span className="memo-hint">
                {view.gone
                  ? "Cancel. If the note is in the graph again, ask the agent to search your notes first."
                  : "Cancel, and ask the agent to search your notes first. The page then shows the words of the note before you remove it."}
              </span>
            </>
          )}
          <span className="memo-actions">
            {readable(view) && (
              <button type="button" className="memo-save" onClick={() => answer("save")}>
                Remove
              </button>
            )}
            <button type="button" className="memo-cancel" onClick={() => answer("cancel")}>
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
            forget_note
            <span className="call-state">{stateText}</span>
          </span>
          <span className={state === "saved" ? "call-query call-gone" : "call-query"}>{note?.text ?? (ref ? `Note ${ref}` : "…")}</span>
          {state === "declined" && <span className="call-end">{KeptText}</span>}
          {state === "failed" && <span className="call-end">{error}</span>}
        </button>
      )}
    </div>
  );
}
