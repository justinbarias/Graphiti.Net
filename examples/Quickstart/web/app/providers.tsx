"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import { CopilotKit } from "@copilotkit/react-core/v2";

// The browser keeps the display name here, so the reader gives it one time.
const NameKey = "quickstart.displayName";

/** The speaker of a note with no valid display name. The server uses the same word (NotesTool.cs). */
export const DefaultSpeaker = "User";

/**
 * The speaker that the server stores for a display name. The rule is the rule of the server: 1 to 40 characters, which
 * are letters, digits, spaces, and the marks . - '. Each other name becomes User.
 */
export function speakerOf(name: string): string {
  // Only the space is trimmed, as on the server. JavaScript and .NET trim other characters differently.
  const trimmed = trimSpaces(name);
  const count = [...trimmed].length;
  return count >= 1 && count <= 40 && /^[\p{L}\p{Nd} .'-]+$/u.test(trimmed) ? trimmed : DefaultSpeaker;
}

/** The name with no space at its two ends. */
export function trimSpaces(name: string): string {
  return name.replace(/^ +| +$/g, "");
}

type Name = { name: string; setName: (name: string) => void };
const NameContext = createContext<Name>({ name: "", setName: () => {} });

/** The display name of the reader: the speaker of each note of the form message. */
export function useDisplayName(): Name {
  return useContext(NameContext);
}

export function Providers({ children }: { children: React.ReactNode }) {
  const [name, setNameState] = useState("");
  // The server renders the page with no name, so the stored name arrives after the first render.
  useEffect(() => {
    try {
      setNameState(window.localStorage.getItem(NameKey) ?? "");
    } catch {
      // A browser that blocks the storage keeps the name for this visit only.
    }
  }, []);

  const setName = useCallback((next: string) => {
    setNameState(next);
    try {
      window.localStorage.setItem(NameKey, next);
    } catch {
      // See above.
    }
  }, []);

  const value = useMemo(() => ({ name, setName }), [name, setName]);
  // The name goes to the server in the forwarded properties of each run. The model does not see it.
  const properties = useMemo(() => ({ displayName: speakerOf(name) }), [name]);

  // The inspector is off, so the page loads nothing from CopilotKit servers.
  return (
    <NameContext.Provider value={value}>
      <CopilotKit runtimeUrl="/api/copilotkit" agentId="default" useSingleEndpoint={false} enableInspector={false} properties={properties}>
        {children}
      </CopilotKit>
    </NameContext.Provider>
  );
}
