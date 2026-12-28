namespace CatMenu.Core
{
    /// <summary>
    /// Isolates all AI-driven gameplay, training, Time-Machine forks, and QA Harness runs from human saves,
    /// progression, achievements, Steam Cloud, and Chronicle UI.
    /// </summary>
    public enum SaveRealm
    {
        Human = 0,
        AiIsolated = 1
    }

    /// <summary>
    /// Operating mode of the CatMenu AI Pilot.
    /// CoachOnly executes 0 actions and stays safely inside SaveRealm.Human.
    /// Any active execution mode switches or forks into SaveRealm.AiIsolated before taking >= 1 action.
    /// </summary>
    public enum AiPilotMode
    {
        CoachOnly = 0,
        Overdrive = 1,
        StandaloneOnnx = 2,
        HeuristicPilot = 3
    }
}
