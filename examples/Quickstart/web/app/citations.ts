// The citations of an answer. The agent writes [^ref] after a statement, with the reference of a section of a tool result.
// The functions here read that form. They do not decide if a reference is known: the page does, from the tool results.

/** The form of a citation: [^ref], with the eight hexadecimal digits of SearchTool.cs. */
const Citation = /\[\^([0-9a-f]{8})\]/g;

/** A part of the text of an answer: plain text, or the reference of a citation. */
export type Part = { text: string } | { ref: string };

/** A text without the spaces and tabs at its end. A regular expression for this is slow on a long run of spaces. */
function trimBlanks(text: string): string {
  let end = text.length;
  while (end > 0 && (text[end - 1] === " " || text[end - 1] === "\t")) {
    end--;
  }

  return text.slice(0, end);
}

/** Splits a text at its citations. The spaces before a citation go away, so that its number stays at the statement. */
export function splitCitations(text: string): Part[] {
  const parts: Part[] = [];
  let at = 0;
  for (const match of text.matchAll(Citation)) {
    const before = trimBlanks(text.slice(at, match.index));
    if (before) {
      parts.push({ text: before });
    }

    parts.push({ ref: match[1] });
    at = match.index + match[0].length;
  }

  if (at < text.length) {
    parts.push({ text: text.slice(at) });
  }

  return parts;
}

/**
 * The text of an answer without a citation that is not complete at its end. The text arrives in small parts, so it can
 * stop inside a citation: "[", "[^", or "[^74a1". A complete text keeps a bracket at its end, but the reader can stop the
 * agent inside a citation.
 */
export function withoutPartialCitation(text: string, streaming: boolean): string {
  const at = text.search(streaming ? /(?<!\\)\[(\^[^\]\s]{0,40})?\s*$/ : /(?<!\\)\[\^[0-9a-f]{0,8}\s*$/);
  return at < 0 ? text : trimBlanks(text.slice(0, at));
}

/** A markdown text without the footnote texts of citations ("[^ref]: text"), which the page does not show. */
export function withoutFootnoteTexts(markdown: string): string {
  return markdown.replace(/^ {0,3}\[\^[0-9a-f]{8}\]:.*(\n|$)/gm, "");
}

/** A node of the HTML tree of a markdown text (hast), with the fields that the page reads. */
type Node = {
  type: string;
  tagName?: string;
  value?: string;
  properties?: Record<string, unknown>;
  children?: Node[];
};

const FootnotePrefix = /^#?user-content-fn-/;

/** The name of a markdown footnote from the address or the id that the parser made. */
function footnoteName(value: unknown): string {
  const name = String(value ?? "").replace(FootnotePrefix, "");
  try {
    return decodeURIComponent(name);
  } catch {
    return name;
  }
}

/** True for a link to a footnote, or back from one, that the markdown parser made. */
function footnoteLink(node: Node, property: "dataFootnoteRef" | "dataFootnoteBackref"): boolean {
  return node.tagName === "a" && node.properties !== undefined && property in node.properties;
}

// The model can also write a footnote text, "[^ref]: text". The parser then makes a list of footnotes. The page writes its
// own list, so the text of a citation goes away. The text of another footnote stays, as a paragraph.
function footnoteTexts(section: Node): Node[] {
  const items = section.children?.find((child) => child.tagName === "ol")?.children?.filter((child) => child.tagName === "li") ?? [];
  return items.flatMap((item) => {
    const name = footnoteName(item.properties?.id);
    if (/^[0-9a-f]{8}$/.test(name)) {
      return [];
    }

    return [{ type: "element", tagName: "p", properties: {}, children: [{ type: "text", value: `[^${name}]: ` }] }, ...(item.children ?? [])];
  });
}

function cleanAll(nodes: Node[], inCode: boolean): Node[] {
  // Two texts side by side become one, so that a citation is never cut between them.
  const merged: Node[] = [];
  for (const node of nodes.flatMap((child) => clean(child, inCode))) {
    const last = merged[merged.length - 1];
    if (node.type === "text" && last?.type === "text") {
      merged[merged.length - 1] = { type: "text", value: (last.value ?? "") + (node.value ?? "") };
    } else {
      merged.push(node);
    }
  }

  return inCode
    ? merged
    : merged.flatMap((node) =>
        node.type === "text"
          ? splitCitations(node.value ?? "").map((part): Node =>
              "ref" in part
                ? { type: "element", tagName: "cite", properties: { dataRef: part.ref }, children: [] }
                : { type: "text", value: part.text },
            )
          : [node],
      );
}

/** Takes the citations out of the children of a node, and returns them. */
function takeCitations(node: Node): Node[] {
  const found: Node[] = [];
  node.children = (node.children ?? []).filter((child) => {
    if (child.tagName === "cite") {
      found.push(child);
      return false;
    }

    found.push(...takeCitations(child));
    return true;
  });
  return found;
}

function clean(node: Node, inCode: boolean): Node[] {
  if (node.type === "text") {
    return [node];
  }

  // HTML in the answer is text, not HTML.
  if (node.type === "raw") {
    return [{ type: "text", value: node.value ?? "" }];
  }

  if (node.type !== "element") {
    return [];
  }

  const properties = node.properties ?? {};
  const reference = node.tagName === "sup" ? node.children?.find((child) => footnoteLink(child, "dataFootnoteRef")) : undefined;
  if (reference) {
    return [{ type: "text", value: `[^${footnoteName(reference.properties?.href)}]` }];
  }

  if (footnoteLink(node, "dataFootnoteBackref")) {
    return [];
  }

  if (node.tagName === "section" && "dataFootnotes" in properties) {
    return cleanAll(footnoteTexts(node), inCode);
  }

  if (node.tagName === "img") {
    return [{ type: "text", value: String(properties.alt ?? "") }];
  }

  const children = cleanAll(node.children ?? [], inCode || node.tagName === "code" || node.tagName === "pre");
  if (node.tagName === "a" && !/^https:\/\//i.test(String(properties.href ?? ""))) {
    return children;
  }

  const result = { ...node, children };
  // A link cannot hold another link, so the citations inside a link go after it.
  return node.tagName === "a" ? [result, ...takeCitations(result)] : [result];
}

/**
 * The last step of the markdown pipeline (a rehype plugin). The text comes from a model that read stored text, so it is
 * not trusted. The step leaves no raw HTML, no image, and no link other than https, and it makes an element "cite" of each
 * citation. The element "cite" comes only from here, because markdown has no form for it.
 */
export function answerPlugin() {
  return (tree: unknown) => {
    const root = tree as Node;
    root.children = cleanAll(root.children ?? [], false);
  };
}
