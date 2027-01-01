using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace StudioBridge
{
    internal enum AgentState { Working, Finished, Failed, Stopped }

    /// <summary>One tool call that an agent made.</summary>
    internal sealed class AgentStep
    {
        internal string CallId { get; set; }
        internal string Tool { get; set; }
        internal JObject Input { get; set; }
        internal bool Done { get; set; }
        internal bool Failed { get; set; }
    }

    /// <summary>An agent that Claude, or another agent, started in this conversation.</summary>
    internal sealed class AgentTask
    {
        internal string Id { get; set; }
        /// <summary>The tool call that started it.</summary>
        internal string CallId { get; set; }
        internal string Description { get; set; }
        internal string Prompt { get; set; }
        internal string Kind { get; set; }
        internal bool? Background { get; set; }
        internal AgentTask Parent { get; set; }
        internal AgentState State { get; set; }
        /// <summary>It is done, but something that it left in the background is not.</summary>
        internal bool Parked { get; set; }
        internal DateTime Started { get; set; }
        internal DateTime? Ended { get; set; }
        internal long Tokens { get; set; }
        internal int ToolUses { get; set; }
        internal long Duration { get; set; }
        internal string Activity { get; set; }
        internal string Error { get; set; }
        internal string Report { get; set; }
        /// <summary>A failure stays marked until the person has opened the agent map.</summary>
        internal bool FailureSeen { get; set; }
        internal List<AgentStep> Steps { get; } = new List<AgentStep>();

        internal bool IsWorking => State == AgentState.Working;

        internal string Word(bool waiting) => IsWorking ? waiting ? "Waiting for your permission" : "Working"
            : State == AgentState.Finished && Parked ? "Waiting on background work" : State.ToString();

        /// <summary>How long it took and how many tokens, such as "1m 5s · 13.3k tokens".</summary>
        internal string Numbers(DateTime now)
        {
            long spent = IsWorking ? (long)(now - Started).TotalMilliseconds
                : Duration > 0 ? Duration : Ended is DateTime ended ? (long)(ended - Started).TotalMilliseconds : 0;
            return string.Join(" · ", new[]
            {
                IsWorking || spent >= 1000 ? AgentTasks.Clock(spent) : null, Tokens > 0 ? AgentTasks.Short(Tokens) + " tokens" : null
            }.Where(part => part != null));
        }
    }

    /// <summary>Something other than an agent that runs in the background, such as a shell command.</summary>
    internal sealed class BackgroundTask
    {
        internal string Id { get; set; }
        internal string Type { get; set; }
        internal string Description { get; set; }
        internal DateTime Started { get; set; }

        internal string TypeName
        {
            get
            {
                switch (Type)
                {
                    case "local_workflow": return "workflow";
                    case "local_bash": return "shell";
                    case "monitor_mcp": case "monitor_ws": return "monitor";
                    case "mcp_task": return "MCP task";
                    case "in_process_teammate": return "teammate";
                    case "remote_agent": return "cloud session";
                    default: return "task";
                }
            }
        }
    }

    /// <summary>Follows the agents and background tasks of a conversation through the events of Claude Code.</summary>
    internal sealed class AgentTasks
    {
        private readonly List<AgentTask> agents = new List<AgentTask>();
        private List<BackgroundTask> tasks = new List<BackgroundTask>();

        internal IReadOnlyList<AgentTask> Agents => agents;
        internal IReadOnlyList<BackgroundTask> Tasks => tasks;
        internal int Working => agents.Count(agent => agent.IsWorking);

        internal AgentTask Find(string id) => id == null ? null : agents.FirstOrDefault(agent => agent.Id == id);
        internal AgentTask OfCall(string callId) => callId == null ? null : agents.FirstOrDefault(agent => agent.CallId == callId);

        /// <summary>Takes in a system event. Returns false if it is not about agents or tasks.</summary>
        internal bool OnSystem(JObject message, DateTime now)
        {
            var agent = Find((string)message["task_id"]);
            switch ((string)message["subtype"])
            {
                case "task_started":
                    // Other tasks count only once they are in the background, which background_tasks_changed tells.
                    if ((string)message["task_type"] == "local_agent") OnStarted(message, agent, now);
                    return true;
                case "task_progress":
                    if (agent == null) return true;
                    Measure(agent, message["usage"]);
                    string step = Text(message["description"]);
                    agent.Activity = Text(message["summary"]) ?? (step != null && step != agent.Description ? step : Text(message["last_tool_name"])) ?? agent.Activity;
                    return true;
                case "task_updated":
                    if (agent == null || !(message["patch"] is JObject patch)) return true;
                    agent.Background = (bool?)patch["is_backgrounded"] ?? agent.Background;
                    agent.Error = Text(patch["error"]) ?? agent.Error;
                    End(agent, (string)patch["status"], now);
                    return true;
                case "task_notification":
                    if (agent == null) return true;
                    Measure(agent, message["usage"]);
                    End(agent, (string)message["status"], now);
                    if (agent.State == AgentState.Finished) agent.Report = Text(message["summary"]) ?? agent.Report;
                    else if (agent.State == AgentState.Failed) agent.Error = agent.Error ?? Text(message["summary"]);
                    return true;
                case "background_tasks_changed":
                    OnBackground(message, now);
                    return true;
                default: return false;
            }
        }

        private void OnStarted(JObject message, AgentTask agent, DateTime now)
        {
            string call = Text(message["tool_use_id"]);
            if (agent == null)
            {
                agents.Add(agent = new AgentTask
                {
                    Id = (string)message["task_id"], CallId = call, Description = Text(message["description"]) ?? "Agent", Prompt = Text(message["prompt"]), Started = now,
                    Parent = Find((string)message["parent_task_id"]) ?? agents.FirstOrDefault(other => call != null && other.Steps.Any(step => step.CallId == call))
                });
            }
            else if (!agent.IsWorking)
            {
                // A message woke an agent that was done.
                agent.Started = now;
                agent.Ended = null;
                agent.Duration = 0;
                agent.Error = null;
                agent.FailureSeen = false;
            }
            agent.State = AgentState.Working;
            agent.Kind = Text(message["subagent_type"]) ?? agent.Kind;
            agent.Background = (bool?)message["is_backgrounded"] ?? agent.Background;
        }

        private void OnBackground(JObject message, DateTime now)
        {
            var listed = (message["tasks"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            var ids = new HashSet<string>(listed.Select(item => (string)item["task_id"]));
            var waiting = new HashSet<string>((message["waiting_task_ids"] as JArray ?? new JArray()).Select(item => (string)item));
            foreach (var agent in agents)
            {
                agent.Parked = waiting.Contains(agent.Id);
                // Its end is reported before this. Without a report it is gone all the same.
                if (agent.IsWorking && agent.Background == true && !ids.Contains(agent.Id)) End(agent, "stopped", now);
            }
            tasks = listed.Where(item => (string)item["task_type"] != "local_agent" && (bool?)item["ambient"] != true).Select(item => new BackgroundTask
            {
                Id = (string)item["task_id"], Type = (string)item["task_type"], Description = Text(item["description"]),
                Started = tasks.FirstOrDefault(task => task.Id == (string)item["task_id"])?.Started ?? now
            }).ToList();
        }

        /// <summary>Takes in a message from inside an agent. Returns false if the agent is not known.</summary>
        internal bool OnMessage(JObject message)
        {
            var agent = Find((string)message["agent_id"]) ?? OfCall((string)message["parent_tool_use_id"]);
            if (agent == null) return false;
            foreach (var block in (message["message"]?["content"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if ((string)block["type"] == "tool_use")
                {
                    string call = (string)block["id"];
                    if (agent.Steps.Any(step => step.CallId == call)) continue;
                    agent.Steps.Add(new AgentStep { CallId = call, Tool = (string)block["name"] ?? "", Input = block["input"] as JObject ?? new JObject() });
                    agent.ToolUses = Math.Max(agent.ToolUses, agent.Steps.Count);
                    // An agent can start before the message with its call arrives.
                    var child = OfCall(call);
                    if (child != null && child != agent && child.Parent == null) child.Parent = agent;
                }
                else if ((string)block["type"] == "tool_result")
                {
                    var step = agent.Steps.FirstOrDefault(item => item.CallId == (string)block["tool_use_id"]);
                    if (step == null) continue;
                    step.Done = true;
                    step.Failed = (bool?)block["is_error"] == true;
                }
            }
            return true;
        }

        /// <summary>
        /// Takes in the result of the call that started an agent, which for a saved conversation is the first sign of it.
        /// Returns null if the call started none.
        /// </summary>
        internal AgentTask OnResult(string callId, JObject input, JObject data, bool failed, string output, DateTime started, DateTime now)
        {
            var agent = OfCall(callId);
            string id = Text(data?["agentId"]);
            if (agent == null)
            {
                if (id == null || Find(id) != null) return null;
                agents.Add(agent = new AgentTask
                {
                    Id = id, CallId = callId, Description = Text(input["description"]) ?? "Agent", Prompt = Text(input["prompt"]), Kind = Text(input["subagent_type"]),
                    Started = started
                });
            }
            if ((string)data?["status"] == "async_launched")
            {
                agent.Background = true;
                return agent;
            }
            agent.Background = agent.Background ?? false;
            if (failed)
            {
                if (agent.IsWorking) agent.Error = agent.Error ?? Text(output);
                End(agent, "failed", now, false);
                return agent;
            }
            End(agent, "completed", now, false);
            agent.Tokens = Math.Max(agent.Tokens, (long?)data?["totalTokens"] ?? 0);
            agent.ToolUses = Math.Max(agent.ToolUses, (int?)data?["totalToolUseCount"] ?? 0);
            if (agent.Duration == 0) agent.Duration = (long?)data?["totalDurationMs"] ?? 0;
            string report = string.Join("\n", (data?["content"] as JArray ?? new JArray()).Where(block => (string)block["type"] == "text").Select(block => (string)block["text"]));
            agent.Report = Text(report) ?? agent.Report;
            return agent;
        }

        /// <summary>Takes in the message by which a saved conversation tells how a background agent ended.</summary>
        internal bool OnNotice(string text, DateTime now)
        {
            if (!text.StartsWith("<task-notification>", StringComparison.Ordinal)) return false;
            var agent = OfCall(Tag("tool-use-id")) ?? Find(Tag("task-id"));
            if (agent == null) return true;
            End(agent, Tag("status"), now);
            if (agent.State == AgentState.Finished) agent.Report = Tag("result") ?? agent.Report;
            else if (agent.State == AgentState.Failed) agent.Error = agent.Error ?? Tag("result") ?? Tag("summary");
            return true;

            string Tag(string name) => Text(Regex.Match(text, $"<{name}>(.*?)</{name}>", RegexOptions.Singleline).Groups[1].Value);
        }

        /// <summary>The turn ended without a result for this call. An agent that it waited for is gone too.</summary>
        internal void Abandon(string callId, DateTime now)
        {
            var agent = OfCall(callId);
            if (agent != null && agent.Background != true) End(agent, "stopped", now, false);
        }

        /// <summary>Claude Code has ended, and everything that it ran with it.</summary>
        internal void EndAll(DateTime now)
        {
            foreach (var agent in agents)
            {
                agent.Parked = false;
                End(agent, "stopped", now, false);
            }
            tasks = new List<BackgroundTask>();
        }

        internal void Clear()
        {
            agents.Clear();
            tasks = new List<BackgroundTask>();
        }

        /// <summary>Sets how an agent ended. A guess, unlike a report, does not replace an end that is known.</summary>
        private static void End(AgentTask agent, string status, DateTime now, bool reported = true)
        {
            AgentState state;
            switch (status)
            {
                case "completed": state = AgentState.Finished; break;
                case "failed": state = AgentState.Failed; break;
                case "killed": case "stopped": state = AgentState.Stopped; break;
                default: return;
            }
            if (!agent.IsWorking && !reported) return;
            agent.State = state;
            agent.Ended = agent.Ended ?? now;
            agent.Activity = null;
        }

        private static void Measure(AgentTask agent, JToken usage)
        {
            agent.Tokens = (long?)usage?["total_tokens"] ?? agent.Tokens;
            agent.ToolUses = Math.Max(agent.ToolUses, (int?)usage?["tool_uses"] ?? 0);
            agent.Duration = (long?)usage?["duration_ms"] ?? agent.Duration;
        }

        private static string Text(JToken value)
        {
            string text = value?.Type == JTokenType.String ? ((string)value).Trim() : null;
            return string.IsNullOrEmpty(text) ? null : text;
        }

        internal static string Clock(long milliseconds)
        {
            long seconds = Math.Max(0, milliseconds) / 1000, minutes = seconds / 60;
            return seconds < 60 ? $"{seconds}s" : minutes < 60 ? $"{minutes}m {seconds % 60}s" : $"{minutes / 60}h {minutes % 60}m";
        }

        internal static string Short(long count) => count >= 1000000 ? (count / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + "M"
            : count >= 1000 ? (count / 1e3).ToString("0.0", CultureInfo.InvariantCulture) + "k" : count.ToString(CultureInfo.InvariantCulture);

        internal static string Count(int count, string noun) => count + " " + noun + (count == 1 ? "" : "s");
    }
}
