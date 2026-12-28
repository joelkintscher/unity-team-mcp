import { readFileSync } from "node:fs";
import { createServer, get, type IncomingMessage, type Server, type ServerResponse } from "node:http";
import { createHash } from "node:crypto";
import { basename, join } from "node:path";
import { fileURLToPath } from "node:url";
import type { Board } from "./board.js";
import { UnityBridge } from "./bridge.js";

/** Tried in order, so that the address usually stays the same and an open page reconnects by itself. */
const PORTS = Array.from({ length: 10 }, (_, i) => 7420 + i);
const PAGE = fileURLToPath(new URL("../public/dashboard.html", import.meta.url));
const UNITY_REFRESH_MS = 2000;

/** Read-only web page about one project's team. Any server process can host it, since the state is shared. */
export class Dashboard {
  private readonly unity: UnityBridge;
  private unityState: object = { connected: false };
  private unityCheckedAt = 0;
  private unityCheck: Promise<void> | undefined;

  private constructor(
    private readonly project: string,
    private readonly dir: string,
    private readonly board: Board,
  ) {
    // Never waits for a reload: the page should say that Unity is away instead.
    this.unity = new UnityBridge(dir, 0);
  }

  /**
   * Starts the dashboard, or finds the one another process already runs for this project.
   * A background dashboard does not keep the process alive.
   */
  static async start(
    project: string,
    dir: string,
    board: Board,
    opts: { background: boolean; ports?: number[] },
  ): Promise<{ url: string; server?: Server }> {
    const dashboard = new Dashboard(project, dir, board);
    for (const port of opts.ports ?? PORTS) {
      const server = createServer((req, res) => {
        dashboard.handle(req, res, port).catch((e: Error) => {
          if (!res.headersSent) res.writeHead(500, { "content-type": "text/plain" });
          res.end(e.message);
        });
      });
      const url = `http://127.0.0.1:${port}/`;
      if (await listen(server, port)) {
        if (opts.background) {
          server.unref();
          server.on("connection", (socket) => socket.unref());
        }
        return { url, server };
      }
      if ((await projectAt(url)) === project) return { url };
    }
    throw new Error("No free port for the dashboard between 7420 and 7429.");
  }

  private async handle(req: IncomingMessage, res: ServerResponse, port: number) {
    // Web pages can point their own domain at 127.0.0.1; the Host header gives them away.
    if (req.headers.host !== `127.0.0.1:${port}` && req.headers.host !== `localhost:${port}`) {
      res.writeHead(403).end();
      return;
    }
    if (req.method !== "GET") {
      res.writeHead(405).end();
      return;
    }
    res.setHeader("x-content-type-options", "nosniff");
    res.setHeader("cross-origin-resource-policy", "same-origin");
    const path = new URL(req.url ?? "/", "http://localhost").pathname;

    if (path === "/") {
      res.setHeader("content-type", "text/html; charset=utf-8");
      res.setHeader("cache-control", "no-cache");
      res.setHeader(
        "content-security-policy",
        "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src 'self' blob:; connect-src 'self'; frame-ancestors 'none'",
      );
      res.end(readFileSync(PAGE));
    } else if (path === "/api/project") {
      sendJson(req, res, { project: this.project });
    } else if (path === "/api/state") {
      sendJson(req, res, await this.state());
    } else if (path === "/api/view") {
      try {
        const shot = await this.unity.call<{ image: string; mime: string }>("screenshot", { view: "game", size: 1280, observer: true }, { timeoutMs: 15_000 });
        res.writeHead(200, { "content-type": shot.mime, "cache-control": "no-store" }).end(Buffer.from(shot.image, "base64"));
      } catch (e) {
        res.writeHead(503, { "content-type": "text/plain; charset=utf-8" }).end((e as Error).message);
      }
    } else {
      const image = /^\/playtests\/([\w-]+)\/(\d+)\.jpg$/.exec(path);
      const data = image && read(join(this.dir, "playtests", image[1]!, `${image[2]}.jpg`));
      if (data) res.writeHead(200, { "content-type": "image/jpeg", "cache-control": "max-age=86400" }).end(data);
      else res.writeHead(404).end();
    }
  }

  private async state() {
    if (Date.now() - this.unityCheckedAt > UNITY_REFRESH_MS) {
      this.unityCheck ??= this.checkUnity().finally(() => (this.unityCheck = undefined));
      // Only the very first request waits; a busy editor must not freeze the page.
      if (!this.unityCheckedAt) await this.unityCheck;
    }
    const board = this.board.snapshot();
    return {
      project: basename(this.project),
      unity: this.unityState,
      ...board,
      playtests: board.playtests.map((p) => {
        const report = read(join(this.dir, "playtests", p.id, "report.json"));
        return { ...p, report: report ? JSON.parse(report.toString("utf8")) : null };
      }),
    };
  }

  private async checkUnity() {
    try {
      const status = await this.unity.call<object>("status", { observer: true }, { timeoutMs: 3000 });
      this.unityState = { connected: true, ...status };
    } catch (e) {
      this.unityState = { connected: false, reason: (e as Error).message };
    }
    this.unityCheckedAt = Date.now();
  }
}

function sendJson(req: IncomingMessage, res: ServerResponse, value: object) {
  const body = JSON.stringify(value);
  const etag = `"${createHash("sha1").update(body).digest("base64url")}"`;
  res.setHeader("etag", etag);
  res.setHeader("cache-control", "no-cache");
  if (req.headers["if-none-match"] === etag) res.writeHead(304).end();
  else res.writeHead(200, { "content-type": "application/json" }).end(body);
}

function read(file: string): Buffer | undefined {
  try {
    return readFileSync(file);
  } catch (e) {
    if ((e as NodeJS.ErrnoException).code === "ENOENT") return undefined;
    throw e;
  }
}

function listen(server: Server, port: number): Promise<boolean> {
  return new Promise((resolve, reject) => {
    server.once("error", (e: NodeJS.ErrnoException) =>
      e.code === "EADDRINUSE" || e.code === "EACCES" ? resolve(false) : reject(e),
    );
    server.listen(port, "127.0.0.1", () => resolve(true));
  });
}

/** Which project the dashboard at this address belongs to, if it is one of ours. */
function projectAt(url: string): Promise<string | undefined> {
  return new Promise((resolve) => {
    const req = get(`${url}api/project`, { agent: false, timeout: 1000 }, (res) => {
      let body = "";
      res.on("data", (c) => (body = (body + c).slice(0, 10_000)));
      res.on("end", () => {
        try {
          resolve(JSON.parse(body).project);
        } catch {
          resolve(undefined);
        }
      });
    });
    req.on("timeout", () => req.destroy());
    req.on("error", () => resolve(undefined));
  });
}
