import { readFileSync } from "node:fs";
import { request } from "node:http";
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";

interface Endpoint {
  port: number;
  token: string;
  pid: number;
}

export class UnityError extends Error {}

/** The connection was refused or Unity is reloading, so the request had no effect and it is safe to send again. */
class NotSent extends Error {}
/** The connection broke after sending, typically because scripts were reloaded. */
class Interrupted extends Error {}

export class UnityBridge {
  constructor(
    private readonly dir: string,
    private readonly reloadMs = 60_000,
  ) {}

  /**
   * Runs a command in the editor. The plugin is unreachable while Unity reloads scripts, so refused
   * connections are retried. Interrupted requests are only repeated if the command has no side effects.
   */
  async call<T>(command: string, params: object = {}, opts: { readOnly?: boolean; timeoutMs?: number } = {}): Promise<T> {
    const deadline = Date.now() + this.reloadMs;
    for (;;) {
      const endpoint = this.endpoint();
      try {
        const response = await this.post(endpoint, { command, params }, opts.timeoutMs ?? 30_000);
        if (response.ok) return response.result as T;
        if (response.retry) throw new NotSent(response.error);
        throw new UnityError(response.error);
      } catch (e) {
        const retry = e instanceof NotSent || (e instanceof Interrupted && opts.readOnly);
        if (!retry) {
          if (e instanceof Interrupted) {
            throw new UnityError(`${e.message} It is unknown whether "${command}" took effect; check before repeating it.`);
          }
          throw e;
        }
        if (Date.now() > deadline) throw new UnityError("Unity is not responding. Is it blocked by a dialog or in Safe Mode?");
        await sleep(250);
      }
    }
  }

  /** Whether an editor with the plugin has this project open. */
  isRunning(): boolean {
    try {
      this.endpoint();
      return true;
    } catch (e) {
      if (e instanceof UnityError) return false;
      throw e;
    }
  }

  private endpoint(): Endpoint {
    let endpoint: Endpoint;
    try {
      endpoint = JSON.parse(readFileSync(join(this.dir, "bridge.json"), "utf8"));
      process.kill(endpoint.pid, 0);
    } catch (e) {
      // EPERM means the process exists but belongs to someone else.
      if ((e as NodeJS.ErrnoException).code !== "EPERM") {
        throw new UnityError("The Unity editor is not running with this project, or the Unity MCP package is not installed in it.");
      }
      endpoint = JSON.parse(readFileSync(join(this.dir, "bridge.json"), "utf8"));
    }
    return endpoint;
  }

  private post(to: Endpoint, body: object, timeoutMs: number): Promise<{ ok: boolean; retry?: boolean; result?: unknown; error: string }> {
    return new Promise((resolve, reject) => {
      const payload = Buffer.from(JSON.stringify(body));
      let connected = false;
      const req = request(
        {
          host: "127.0.0.1",
          port: to.port,
          method: "POST",
          agent: false,
          headers: {
            authorization: `Bearer ${to.token}`,
            "content-type": "application/json",
            "content-length": payload.length,
          },
        },
        (res) => {
          const chunks: Buffer[] = [];
          res.on("data", (c) => chunks.push(c));
          res.on("error", fail);
          res.on("end", () => {
            try {
              resolve(JSON.parse(Buffer.concat(chunks).toString("utf8")));
            } catch {
              reject(new Interrupted(`Unity sent an incomplete answer (HTTP ${res.statusCode}).`));
            }
          });
        },
      );
      const fail = (e: Error) =>
        reject(connected ? new Interrupted(`The connection to Unity broke (${e.message}).`) : new NotSent(e.message));
      req.on("socket", (s) => s.once("connect", () => (connected = true)));
      req.on("error", fail);
      req.setTimeout(timeoutMs, () => req.destroy(new Error(`no answer within ${timeoutMs / 1000}s`)));
      req.end(payload);
    });
  }
}
