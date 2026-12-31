"use client";

import { useEffect, useRef } from "react";
import { CopilotChat, useAgent, useConfigureSuggestions, useInterrupt, useRenderTool } from "@copilotkit/react-core/v2";
import { z } from "zod";
import { AnswerMessage } from "./answer";
import { ForgetRow } from "./forget-row";
import { Inspector } from "./inspector";
import { NoteRow } from "./note-row";
import { StoreProvider, useStore } from "./store";
import { ToolCallRow } from "./tool-call";

const questions = [
  "What can the eSafety Commissioner do about cyberbullying material that targets a child?",
  "What is a social media service under the Act?",
  "What happens to the basic online safety expectations under the Digital Duty of Care Bill, and from which date?",
];

// One object for each render, so that CopilotKit does not mount the messages again.
const messageView = { assistantMessage: AnswerMessage };

type Resolve = (payload?: unknown, interruptId?: string) => Promise<unknown>;
type Waiting = { id: string; toolCallId?: string };
type AgentMessages = { messages: { role: string; toolCalls?: { id: string; function: { name: string; arguments: string } }[] }[] };

/**
 * The link from an interrupt of the server to the row of its tool call. The server stops the run before a write and
 * asks for approval. This element draws nothing: it gives the two answers to the store, and the row of the call shows
 * the buttons. The server honors an answer only if it has the tool call, so the answer takes the call from the
 * messages of the agent. The server runs the call that the model proposed, also if a page sends other arguments.
 */
function Approvals({ agent, interrupts, resolve }: { agent: AgentMessages; interrupts: Waiting[]; resolve: Resolve }) {
  const { offer, fail } = useStore();
  const now = useRef({ agent, resolve });
  now.current = { agent, resolve };
  // The ids are opaque texts of the server. The key keeps them as a list, so no character of an id is a separator.
  const key = JSON.stringify(interrupts.map((interrupt) => [interrupt.id, interrupt.toolCallId ?? ""]));
  // The interrupts that the page answered with no question to the reader.
  const answered = useRef(new Set<string>());
  useEffect(() => {
    const ids: string[] = [];
    for (const [interruptId, toolCallId] of JSON.parse(key) as [string, string][]) {
      if (!toolCallId) {
        continue;
      }

      const callOf = () =>
        now.current.agent.messages
          .flatMap((message) => (message.role === "assistant" ? (message.toolCalls ?? []) : []))
          .find((toolCall) => toolCall.id === toolCallId);
      const answer = (approved: boolean) => {
        const call = callOf();
        let args: unknown = {};
        try {
          args = JSON.parse(call?.function.arguments || "{}");
        } catch {
          args = {};
        }

        const toolCall = { callId: toolCallId, name: call?.function.name ?? "remember", arguments: args };
        now.current.resolve({ approved, toolCall }, interruptId).catch((error: unknown) => fail(error instanceof Error ? error.message : String(error)));
      };

      // Only a change of the notes asks the reader. The page has a row with two answers for remember and for
      // forget_note. If the server asks about a search, the page says yes, because a search changes nothing. It says
      // no for each other tool. Without this, the run waits for an answer that no row can give.
      const name = callOf()?.function.name;
      if (name !== "remember" && name !== "forget_note") {
        if (!answered.current.has(interruptId)) {
          answered.current.add(interruptId);
          answer(name === "search_legislation" || name === "search_notes");
        }

        continue;
      }

      ids.push(toolCallId);
      offer(toolCallId, { save: () => answer(true), cancel: () => answer(false) });
    }

    return () => ids.forEach((id) => offer(id, null));
  }, [key, offer, fail]);
  return <></>;
}

function Workspace() {
  useConfigureSuggestions({
    suggestions: questions.map((message) => ({ title: message, message })),
    available: "always",
  });

  // The AG-UI events of each tool call of the backend agent, as they arrive. The status of the renderer below does not
  // show the event TOOL_CALL_END of a backend tool, so the page records the events from the agent.
  const { agent } = useAgent({ agentId: "default" });
  const { mark, keep, fail, settle, pending, decisions } = useStore();
  useEffect(() => {
    const subscription = agent.subscribe({
      onToolCallStartEvent: ({ event }) => mark(event.toolCallId, "start"),
      onToolCallArgsEvent: ({ event }) => mark(event.toolCallId, "args"),
      onToolCallEndEvent: ({ event }) => mark(event.toolCallId, "end"),
      onToolCallResultEvent: ({ event }) => {
        mark(event.toolCallId, "result");
        // The result of a write comes only in this event. The messages of the page hold the answer of the reader.
        keep(event.toolCallId, typeof event.content === "string" ? event.content : JSON.stringify(event.content));
      },
      onRunErrorEvent: ({ event }) => fail(event.message),
      onRunFailed: ({ error }) => fail(error.message),
      // A run that ends with no result for an approved write: the row must not say "The write runs" for ever.
      onRunFinalized: () => settle(),
    });
    return () => subscription.unsubscribe();
  }, [agent, mark, keep, fail, settle]);

  // The renderer of the tool of the .NET agent. CopilotKit draws it again as the call changes: with the arguments so
  // far while they arrive, and with the status complete and the result text when the result arrives.
  useRenderTool(
    {
      name: "search_legislation",
      parameters: z.object({ query: z.string() }),
      render: ({ toolCallId, status, parameters, result }) => (
        <ToolCallRow tool="search_legislation" toolCallId={toolCallId} status={status} query={parameters.query ?? ""} result={result} />
      ),
    },
    [],
  );
  useRenderTool(
    {
      name: "search_notes",
      parameters: z.object({ query: z.string() }),
      render: ({ toolCallId, status, parameters, result }) => (
        <ToolCallRow tool="search_notes" toolCallId={toolCallId} status={status} query={parameters.query ?? ""} result={result} />
      ),
    },
    [],
  );
  useRenderTool(
    {
      name: "remember",
      parameters: z.object({ form: z.string(), content: z.string() }),
      render: ({ toolCallId, status, parameters }) => (
        <NoteRow toolCallId={toolCallId} status={status} form={parameters.form ?? ""} content={parameters.content ?? ""} />
      ),
    },
    [],
  );

  useRenderTool(
    {
      name: "forget_note",
      parameters: z.object({ ref: z.string() }),
      render: ({ toolCallId, status, parameters }) => <ForgetRow toolCallId={toolCallId} status={status} noteRef={parameters.ref ?? ""} />,
    },
    [],
  );

  // The confirm step of a write. The element is not in the chat: the row of the tool call shows the two buttons.
  const approvals = useInterrupt({
    renderInChat: false,
    enabled: (event) => (event.value as { reason?: string } | null)?.reason === "tool_call",
    render: ({ interrupts, resolve }) => <Approvals agent={agent} interrupts={interrupts} resolve={resolve} />,
  });

  // The reader answers a waiting note first. A message that the reader sends before the answer waits on the page, so
  // the input and the example questions take no answer until then.
  const waiting = Object.keys(pending).some((id) => decisions[id] === undefined);
  const chat = useRef<HTMLDivElement>(null);
  useEffect(() => {
    chat.current
      ?.querySelectorAll<HTMLElement>('[data-testid="copilot-chat-input"], [data-testid="copilot-suggestions"]')
      .forEach((element) => {
        element.inert = waiting;
      });
  }, [waiting]);

  return (
    <div className="shell">
      <aside className="rail dark">
        <header>
          <h1>Australian Online Safety Legislative Agent</h1>
          <p>An agent answers from a temporal graph of the Online Safety Act 2021 and the Digital Duty of Care Bill 2026. Each search of the graph shows as a row in the conversation. The agent also keeps notes on your case. You confirm each note.</p>
        </header>
        <div className="chat" ref={chat} data-waiting={waiting}>
          <CopilotChat
            messageView={messageView}
            labels={{ chatInputPlaceholder: "Ask about the Act or the Bill", welcomeMessageText: "Ask a question, or start with one of these." }}
          />
          {approvals}
        </div>
        <footer>
          Act: Federal Register of Legislation, <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a>. Bill: Parliament of
          Australia, as passed by both Houses.
        </footer>
      </aside>
      <main id="result" className="result" tabIndex={-1}>
        <Inspector />
      </main>
    </div>
  );
}

export default function Page() {
  return (
    <StoreProvider>
      <Workspace />
    </StoreProvider>
  );
}
