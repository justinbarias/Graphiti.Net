"use client";

import { createContext, useContext, useLayoutEffect, useMemo, useRef, useState, type ComponentProps, type ComponentType, type JSX } from "react";
import { CopilotChatAssistantMessage } from "@copilotkit/react-core/v2";
import { answerPlugin, splitCitations, withoutFootnoteTexts, withoutPartialCitation } from "./citations";
import { sourceParts } from "./result";
import { useStore } from "./store";

type RendererProps = ComponentProps<typeof CopilotChatAssistantMessage.MarkdownRenderer>;

/** The number of each footnote of one answer, by the reference of its section. */
const Numbers = createContext<ReadonlyMap<string, number>>(new Map());

/** A link to the text of a cited section in the result area. */
function FootnoteLink({ refId, number, children }: { refId: string; number: number; children: React.ReactNode }) {
  const { citations, cited, cite } = useStore();
  const citation = citations.get(refId);
  return (
    <a
      href="#result"
      className="footnote"
      aria-current={cited?.ref === refId ? "true" : undefined}
      aria-label={`Footnote ${number}: ${citation?.section.section_id ?? "unknown"}. Show the text of the section.`}
      title={citation?.section.section_id}
      onClick={(event) => {
        event.preventDefault();
        cite(refId, number, event.currentTarget);
      }}
    >
      {children}
    </a>
  );
}

/** One citation in the text. A reference that is in no tool result of the conversation is not a link: it shows as it is. */
function Citation(props: { "data-ref"?: string }) {
  const numbers = useContext(Numbers);
  const refId = props["data-ref"] ?? "";
  const number = numbers.get(refId);
  if (number === undefined) {
    return <span data-ref={refId}>[^{refId}]</span>;
  }

  return (
    <sup data-ref={refId}>
      <FootnoteLink refId={refId} number={number}>
        {number}
      </FootnoteLink>
    </sup>
  );
}

/** A plain HTML element. The elements of Streamdown have buttons, large sizes, and code that this page does not use. */
function plain<T extends keyof JSX.IntrinsicElements>(tag: T, as: keyof JSX.IntrinsicElements = tag) {
  const Tag = as as unknown as ComponentType<Record<string, unknown>>;
  return function Plain({ node, ...props }: Record<string, unknown>) {
    return <Tag {...props} />;
  };
}

function Table({ children }: { children?: React.ReactNode }) {
  return (
    // The table can be wider than the rail. It then scrolls, and the keyboard can scroll it too.
    <div className="answer-table" role="region" aria-label="Table" tabIndex={0}>
      <table>{children}</table>
    </div>
  );
}

function Link({ href, children }: { href?: string; children?: React.ReactNode }) {
  return (
    <a href={href} target="_blank" rel="noopener noreferrer">
      {children}
    </a>
  );
}

const tags = ["p", "strong", "ul", "ol", "li", "thead", "tbody", "tr", "th", "td", "blockquote", "code", "pre", "hr", "sup", "sub"] as const;

// The page has the heading of level 1, so the headings of an answer start at level 2. Streamdown does not draw again if
// this object changes, so it is one object for all answers. A citation reads its number from the context.
const components = {
  ...Object.fromEntries(tags.map((tag) => [tag, plain(tag)])),
  h1: plain("h1", "h2"),
  h2: plain("h2"),
  h3: plain("h3", "h2"),
  h4: plain("h4", "h3"),
  h5: plain("h5", "h3"),
  h6: plain("h6", "h3"),
  table: Table,
  a: Link,
  cite: Citation,
} as RendererProps["components"];

const rehypePlugins: RendererProps["rehypePlugins"] = [answerPlugin];

/** The list of footnotes: for each section, its name, the change of the Bill, and its place in the document. */
function Footnotes({ refs }: { refs: string[] }) {
  const { citations } = useStore();
  return (
    <section className="footnotes" aria-label="Footnotes of this answer">
      <h2>Footnotes</h2>
      <ol>
        {refs.map((refId, i) => {
          const section = citations.get(refId)?.section;
          const part = section ? sourceParts([section.section_id])[0] : undefined;
          return (
            <li key={refId}>
              <FootnoteLink refId={refId} number={i + 1}>
                <b aria-hidden="true">{i + 1}</b>
                <span>
                  {part?.section}
                  <small>{part && part.notes.length > 0 ? `${part.notes.join(", ")} of the Bill` : section?.chain}</small>
                </span>
              </FootnoteLink>
            </li>
          );
        })}
      </ol>
    </section>
  );
}

/** The references of the citations that a part of the page shows, in the order of their first use. */
function shownRefs(element: Element | null | undefined): string[] {
  const citations = [...(element?.querySelectorAll<HTMLElement>("[data-ref]") ?? [])];
  return [...new Set(citations.map((citation) => citation.dataset.ref ?? ""))];
}

function AnswerBody({ content, ...props }: RendererProps) {
  const { citations } = useStore();
  const body = useRef<HTMLDivElement>(null);
  const [shown, setShown] = useState<string[]>([]);

  // The numbers follow the citations that the page shows, because only the markdown parser knows which text is a citation
  // and which is code. Streamdown draws a new part of the text later than this component, so an observer reads the change.
  // It runs before the browser paints.
  useLayoutEffect(() => {
    const read = () => {
      const next = shownRefs(body.current);
      setShown((before) => (before.join() === next.join() ? before : next));
    };
    read();
    const observer = new MutationObserver(read);
    observer.observe(body.current!, { subtree: true, childList: true, attributes: true, attributeFilter: ["data-ref"] });
    return () => observer.disconnect();
  }, []);

  const refs = useMemo(() => shown.filter((ref) => citations.has(ref)), [shown, citations]);
  const numbers = useMemo(() => new Map(refs.map((ref, i) => [ref, i + 1])), [refs]);
  return (
    <Numbers value={numbers}>
      <div className="answer">
        <div ref={body}>
          <CopilotChatAssistantMessage.MarkdownRenderer {...props} content={content} components={components} rehypePlugins={rehypePlugins} />
        </div>
        {props.mode !== "streaming" && refs.length > 0 && <Footnotes refs={refs} />}
      </div>
    </Numbers>
  );
}

/** The markdown of one answer, with its citations as footnotes. The list of footnotes shows when the answer is complete. */
function AnswerText({ content, ...props }: RendererProps) {
  const text = withoutPartialCitation(content, props.mode === "streaming");
  // A message that only calls the tool has no text.
  return text.trim() === "" ? null : <AnswerBody {...props} content={text} />;
}

/** The text of an answer for the clipboard: the number of each footnote in the place of its reference, and the list. */
function copyText(content: string, refs: string[], citations: ReturnType<typeof useStore>["citations"]): string {
  const body = splitCitations(withoutFootnoteTexts(withoutPartialCitation(content, false)))
    .map((part) => ("text" in part ? part.text : refs.includes(part.ref) ? ` [${refs.indexOf(part.ref) + 1}]` : ` [^${part.ref}]`))
    .join("")
    .trimEnd();
  const list = refs.map((ref, i) => `${i + 1}. ${citations.get(ref)?.section.section_id}`);
  return list.length > 0 ? `${body}\n\n${list.join("\n")}\n` : body;
}

/** A message of the agent: the message of CopilotKit with the text and the copy button of this page. */
function Message(props: ComponentProps<typeof CopilotChatAssistantMessage>) {
  const { citations } = useStore();
  const { content } = props.message;
  return (
    <CopilotChatAssistantMessage
      {...props}
      markdownRenderer={AnswerText}
      copyButton={{
        onClick: async (event) => {
          const message = event.currentTarget.closest("[data-message-id]");
          const refs = shownRefs(message).filter((ref) => citations.has(ref));
          await navigator.clipboard.writeText(copyText(content ?? "", refs, citations));
          return true;
        },
      }}
    />
  );
}

// The slot of CopilotKit has the type of its own component, with the parts of that component as members. It draws the
// component and does not read the parts.
export const AnswerMessage = Message as unknown as typeof CopilotChatAssistantMessage;
