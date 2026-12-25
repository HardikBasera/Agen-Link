#!/usr/bin/env node
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { tools } from "./tools.js";
import { noteEditor } from "./editor.js";
import { handoverInstructions } from "./handover.js";
import { Says } from "./says.js";
import { memoryInstructions } from "./userMemory.js";

const PORT = Number.parseInt(process.env.AGEN_LINK_PORT ?? "6577", 10);

// The user switched to this AI and their earlier work waits: that comes first. While the user's personal memory is on, one
// sentence tells the AI that it exists. Neither: nothing is sent.
const instructions = [handoverInstructions(), memoryInstructions()].filter(Boolean).join(" ");
noteEditor(PORT);

const server = new McpServer(
  {
    name: "agen-link",
    version: "0.5.2",
  },
  instructions ? { instructions } : undefined,
);

for (const tool of tools) {
  const { description, schema: inputSchema, annotations, meta: _meta } = tool;
  server.registerTool(tool.name, { description, inputSchema, annotations, _meta }, async (args: Record<string, unknown>) => {
    try {
      const data = await tool.run(PORT, args ?? {});
      // A tool that answers in plain text (the personal memory) is passed on as it is, not as a quoted JSON string.
      return { content: [{ type: "text" as const, text: typeof data === "string" ? data : JSON.stringify(data, null, 2) }] };
    } catch (err) {
      // The memory's own sentences ("Similar notes exist ...") are written for the AI and stay as they are.
      const text = err instanceof Says ? err.message : `Error: ${(err as Error).message}`;
      return { content: [{ type: "text" as const, text }], isError: true };
    }
  });
}

async function main(): Promise<void> {
  const transport = new StdioServerTransport();
  await server.connect(transport);
  // stdout is the MCP JSON-RPC channel — log only to stderr.
  process.stderr.write(`[agen-link-mcp] ready; targeting Agen-Link on 127.0.0.1:${PORT}\n`);
}

main().catch((e: unknown) => {
  process.stderr.write(`[agen-link-mcp] fatal: ${(e as Error)?.message ?? String(e)}\n`);
  process.exit(1);
});
