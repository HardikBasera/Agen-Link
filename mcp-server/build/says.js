/**
 * A plain sentence for the AI that also means "this did not work". The server sends it as it is (no "Error:" in
 * front) and marks the result as an error, so that the Chat does not show a step as done when nothing was done.
 */
export class Says extends Error {
}
