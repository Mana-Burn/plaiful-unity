using System.Collections.Generic;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// The onboarding steps an example build ships, in Plaiful's step model. Your game builds this list from its own
    /// step definitions (ScriptableObjects, a table, code), mapping each field to the model: the ids stay the same in
    /// every build and environment, children are listed by id, and the kinds (<c>Popup</c>, <c>Arrow</c>,
    /// <c>PlayerLevel</c>…) are the ones your vocabulary declares (<c>plaiful onboarding vocab publish</c>). The same list
    /// is exported for the CMS (Tools > Plaiful > Export built-in onboarding steps) and merged with the server's at launch.
    /// </summary>
    public static class ExampleBuiltInSteps
    {
        /// <summary>Every built-in step: two root groups, the first with two children that run one at a time.</summary>
        public static List<OnboardingStep> All()
        {
            return new List<OnboardingStep>
            {
                new OnboardingStep
                {
                    StepId = "welcome",
                    DisplayName = "Welcome",
                    Intent = "Teach",
                    SortOrder = 0,
                    SerialChildren = true,
                    IsRequired = true,
                    AnalyticsStepNumber = 1,
                    Trigger = new OnboardingTrigger { Mode = "Immediate" },
                    Actions = new List<OnboardingAction>
                    {
                        new OnboardingAction("Popup").Set("dialogue_text", "Welcome, traveller. Let's learn the basics.").Set("blocks_input", true),
                    },
                    Children = new List<string> { "welcome.move", "welcome.jump" },
                },
                new OnboardingStep
                {
                    StepId = "welcome.move",
                    DisplayName = "Move",
                    Intent = "Teach",
                    ParentStepId = "welcome",
                    SortOrder = 0,
                    AnalyticsStepNumber = 2,
                    Trigger = new OnboardingTrigger { Mode = "Immediate" },
                    Actions = new List<OnboardingAction>
                    {
                        new OnboardingAction("Arrow").Set("target_element_tag", "joystick"),
                        new OnboardingAction("WaitForAction").Set("wait_for_event", "player.moved"),
                    },
                },
                new OnboardingStep
                {
                    StepId = "welcome.jump",
                    DisplayName = "Jump",
                    Intent = "Prod",
                    ParentStepId = "welcome",
                    SortOrder = 1,
                    AnalyticsStepNumber = 3,
                    Trigger = new OnboardingTrigger
                    {
                        Mode = "Polling",
                        PollingInterval = 1,
                        ConfusionThreshold = 0.6,
                        Conditions = new List<OnboardingCondition>
                        {
                            new OnboardingCondition { Type = "StepCompleted", StringValue = "welcome.move" },
                        },
                    },
                    Actions = new List<OnboardingAction> { new OnboardingAction("Arrow").Set("target_element_tag", "jump_button") },
                },
                new OnboardingStep
                {
                    StepId = "first_reward",
                    DisplayName = "First reward",
                    Intent = "Celebrate",
                    SortOrder = 1,
                    IndependentRoot = true,
                    AnalyticsStepNumber = 4,
                    Trigger = new OnboardingTrigger
                    {
                        Mode = "EventDriven",
                        EventClassName = "LevelCompleted",
                        MaxTriggerCount = 1,
                        Conditions = new List<OnboardingCondition>
                        {
                            new OnboardingCondition { Type = "PlayerLevel", Comparison = "GreaterThanOrEqual", NumericValue = 2 },
                        },
                    },
                    Actions = new List<OnboardingAction> { new OnboardingAction("Celebration").Set("celebration_text", "Level up!") },
                },
            };
        }
    }
}
