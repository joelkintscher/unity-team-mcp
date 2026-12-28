import { join } from "node:path";
import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { CallToolResult, ServerNotification, ServerRequest } from "@modelcontextprotocol/sdk/types.js";
import type { RequestHandlerExtra } from "@modelcontextprotocol/sdk/shared/protocol.js";
import { z } from "zod";
import { Board } from "./board.js";
import { UnityBridge } from "./bridge.js";
import { History } from "./history.js";
import { findProject, stateDir } from "./project.js";

export type Server = McpServer;
export type Extra = RequestHandlerExtra<ServerRequest, ServerNotification>;

export interface Image {
  label?: string;
  image: string;
  mime: string;
}

interface Context {
  project: string;
  dir: string;
  board: Board;
  history: History;
  unity: UnityBridge;
  /** Identity of callers that never joined. They share one per connection, so locks still apply to them. */
  self: () => string;
}

let context: Context | undefined;

/** Created on first use, so that a missing project is reported by the tools instead of a server that does not start. */
export function ctx(): Context {
  if (!context) {
    const project = findProject();
    const dir = stateDir(project);
    const leaseMinutes = Number(process.env.UNITY_MCP_LEASE_MINUTES || 20);
    if (!(leaseMinutes > 0)) throw new Error("UNITY_MCP_LEASE_MINUTES must be a positive number.");
    const board = new Board(join(dir, "board.db"), leaseMinutes * 60_000, Date.now, join(dir, "team.json"));
    let self: string | undefined;
    context = {
      project,
      dir,
      board,
      history: new History(project, dir),
      unity: new UnityBridge(dir),
      self: () => (self ??= board.join("solo")),
    };
  }
  return context;
}

export const agentRequired = z.string().describe("Your id from team_join");
export const agentOptional = agentRequired.optional().describe("Your id from team_join; omit only when working alone");

export const text = (value: unknown): CallToolResult => ({
  content: [{ type: "text", text: typeof value === "string" ? value : JSON.stringify(value) }],
});

export const withImages = (value: unknown, images: Image[]): CallToolResult => ({
  content: [
    ...text(value).content,
    ...images.flatMap((i) => [
      ...(i.label ? [{ type: "text" as const, text: i.label }] : []),
      { type: "image" as const, data: i.image, mimeType: i.mime },
    ]),
  ],
});

/** Tells the client that a long call is still alive, if it asked for that. */
export async function progress(extra: Extra, seconds: number) {
  const progressToken = extra._meta?.progressToken;
  if (progressToken === undefined) return;
  await extra.sendNotification({ method: "notifications/progress", params: { progressToken, progress: seconds } });
}
