using System;
using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.Tools;

namespace LightingTutor
{
    /// <summary>
    /// Lets the model mark the CURRENT lighting step as completed once it judges
    /// (from the conversation and any photos) that the user finished it. Writes
    /// "completed": true back to lighting_plan.json via the tracker and returns the
    /// next step, so the model can introduce it in the same reply.
    ///
    /// Registered by <see cref="LightingTutorService"/>; no manual setup needed.
    /// </summary>
    public class MarkStepCompletedTool : IRealtimeTool
    {
        private readonly LightingPlanTracker _tracker;
        private readonly Action _onAllStepsCompleted;

        public MarkStepCompletedTool(LightingPlanTracker tracker, Action onAllStepsCompleted = null)
        {
            _tracker = tracker;
            _onAllStepsCompleted = onAllStepsCompleted;
        }

        public string Name => "mark_step_completed";

        public string Description =>
            "Mark the CURRENT lighting setup step as completed (writes completed=true to the plan). " +
            "Call this only after judging, from the conversation and any photos the user sent, that " +
            "the current step is finished or substantially finished. The result tells you which step " +
            "to guide next; introduce it to the user in your reply.";

        public JObject ParametersSchema => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["reason"] = new JObject
                {
                    ["type"] = "string",
                    ["description"] = "使用一句简短的简体中文说明该步骤为何可以判定为已完成。",
                },
            },
        };

        public Task<string> ExecuteAsync(JObject arguments)
        {
            if (_tracker == null || !_tracker.HasPlan)
                return Task.FromResult(new JObject
                {
                    ["error"] = "尚未加载灯光方案，请先提醒用户生成方案。"
                }.ToString());

            var completed = _tracker.MarkCurrentStepCompleted();
            if (completed == null)
                return Task.FromResult(new JObject
                {
                    ["error"] = "所有步骤都已完成，无需再次标记。"
                }.ToString());

            var result = new JObject
            {
                ["completed_step"] = (string)completed["title"] ?? (string)completed["id"] ?? "",
            };

            var next = _tracker.CurrentStep;
            if (next != null)
            {
                result["next_step_number"] = _tracker.CurrentStepIndex + 1;
                result["total_steps"] = _tracker.StepCount;
                result["next_step"] = next;
            }
            else
            {
                result["all_steps_completed"] = true;
                _onAllStepsCompleted?.Invoke();
            }
            return Task.FromResult(result.ToString());
        }
    }
}
