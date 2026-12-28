#!/usr/bin/env node
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { z } from "zod";
import { ctx } from "./context.js";
import { Dashboard } from "./dashboard.js";
import { registerTeamTools } from "./team-tools.js";
import { registerUnityTools } from "./unity-tools.js";

const INSTRUCTIONS = `Controls a running Unity 6 editor and coordinates several agents working on one project.

Working alone: use the unity_* tools directly; "agent" is optional.
Working as a team: one lead calls task_plan. Every agent, the lead included, calls team_join once and passes the returned id as "agent" to every call. Workers loop: task_next -> do the work -> task_update. Subagents that share this connection need their own ids.

- task_next locks the task's resources for you. Never edit files in Assets that another agent has locked: your file tools do not know about the locks, only the unity_* tools enforce them. Stay within your task's resources; only changes there can be reviewed and undone.
- After changing scripts, call unity_compile and fix every error before anything else. A broken script blocks the whole team.
- Prove gameplay changes with unity_playtest rather than assuming they work. Look at your work with unity_screenshot. Run unity_check before you finish.
- An agent that makes no call for a while loses its tasks and locks. Call team_note during long work.`;

if (process.argv[2] === "dashboard") {
  // Standalone, independent of any agent session.
  const { url, server } = await Dashboard.start(ctx(), { background: false });
  console.log(server ? `Dashboard: ${url} (Ctrl+C to stop)` : `The dashboard is already running: ${url}`);
} else {
  const server = new McpServer({ name: "unity-mcp", version: "0.2.0" }, { instructions: INSTRUCTIONS });
  registerTeamTools(server);
  registerUnityTools(server);

  server.registerPrompt(
    "team",
    {
      description: "Split a goal across several agents and lead them to a tested result",
      argsSchema: { goal: z.string().describe("What to build or change") },
    },
    ({ goal }) => ({
      messages: [
        {
          role: "user",
          content: {
            type: "text",
            text: `Lead a team of agents that builds this in the Unity project: ${goal}

1. Look at the project first (unity_status, unity_hierarchy, the scripts that matter). Call team_join with role "lead". Call dashboard and give the user the link so they can follow along.
2. Create the plan with task_plan. Put shared interfaces and data types in an early task the others depend on. Give each task narrow resources, scene branches instead of whole scenes. Set requiresPlaytest on tasks that change gameplay. End with a task that depends on everything and plays through the result.
3. Read the analysis. If tasks compete for the same resources, consider splitting them differently.
4. Start as many subagents as suggestedAgents says, at most 4. Tell each one: call team_join with its own name, then repeat task_next (with wait: 120) -> work -> task_update until task_next reports allDone, or that nothing is left that it could do.
5. Follow team_status. Review finished work with task_changes, and use task_undo if a task went wrong. Reopen or replace failed tasks. When all are done, summarize what was built and what the last playtest showed.`,
          },
        },
      ],
    }),
  );

  await server.connect(new StdioServerTransport());
}
