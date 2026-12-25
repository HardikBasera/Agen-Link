/**
 * A plain sentence for the AI that also means "this did not work". The server sends it as it is (no "Error:" in
 * front) and marks the result as an error, so that the Chat does not show a step as done when nothing was done.
 */
export class Says extends Error {}

/**
 * What a newly started AI is told while the user's work with other AIs waits for it. The Unity side puts the same sentence
 * first into the start prompt of Claude and ChatGPT (HandoverPrompt in Cli/CliProvider.cs): change both or neither.
 * ChatGPT's newest models see only the first 247 characters of a tool server's instructions.
 * @param from the AIs as people know them: "Claude", "Claude and Gemini"
 */
export const handoverSentence = (from: string): string =>
  `The user worked on this project with ${from} and has now switched to you. ` +
  "Before your first answer, call the tool agen_handover once: it returns a short record of that work.";

// The tool's description: the first one follows that sentence, the second one stands alone while nothing waits. Sent with
// every session, so at most 300 characters (tools/test/handover.test.mjs).
export const HANDOVER_WAITING = "page 1 and up returns the longer record.";
export const HANDOVER =
  "A short record of what the user did in this project in other conversations, also with other AIs. Call it when the user " +
  "refers to earlier work that you don't know. page 1 and up returns the longer record, newest first.";

// Answers of the tool. The first one is also Unity's (NothingSentence in HandoverHost.cs).
export const NO_EARLIER_WORK = "There is no earlier work here.";
export const HANDOVER_NOT_NOW = "The record can't be read right now: it needs the Unity Editor with Agen-Link open. Go on without it.";
