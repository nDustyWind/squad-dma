namespace squad_dma.Source.Misc
{
    /// <summary>
    /// The status line of the console: one short message each time the app moves to a new step (Squad found, in the menu,
    /// in a match, spawned...). A message is only printed when it differs from the last one of its channel, so a step that is
    /// polled many times a second says so once. <see cref="Reset"/> lets the same message print again, e.g. in the next match.
    /// </summary>
    public static class SessionLog
    {
        private enum Channel { Process, Match, Player }

        private static readonly string[] Last = new string[3];
        private static readonly object Gate = new();

        public static void Process(string message) => Write(Channel.Process, message);
        public static void Match(string message) => Write(Channel.Match, message);
        public static void Player(string message) => Write(Channel.Player, message);

        /// <summary>Forgets the match and player messages so a new match starts with a clean line.</summary>
        public static void Reset()
        {
            lock (Gate)
            {
                Last[(int)Channel.Match] = null;
                Last[(int)Channel.Player] = null;
            }
        }

        private static void Write(Channel channel, string message)
        {
            lock (Gate)
            {
                if (Last[(int)channel] == message)
                    return;
                Last[(int)channel] = message;
            }

            Logger.Info($"[Status] {message}");
        }
    }

    /// <summary>The steps between the game being started and a match being attached to, in the order they happen.</summary>
    public enum AttachStep
    {
        /// <summary>No check has run yet.</summary>
        Unknown,
        /// <summary>Not started, or no world yet.</summary>
        StartingGame,
        /// <summary>A world exists but it is not a match: the main menu, or between maps.</summary>
        MainMenu,
        /// <summary>A match world exists, its game state is not there yet.</summary>
        Loading,
        /// <summary>The game state is there; the controller, player state, teams and actors are still arriving.</summary>
        Joining,
        /// <summary>Everything is there; checking that it stays the same.</summary>
        Settling,
        Attached,
    }

    /// <summary>The words for each step: on the radar, in the status pill and in the console.</summary>
    public static class SessionStatus
    {
        public const string ProcessMissing = "Waiting for Squad to start...";
        public const string ProcessConnecting = "Connecting to Squad...";
        public const string ReadingPlayer = "Reading the local player...";

        public static string Radar(AttachStep step) => step switch
        {
            AttachStep.StartingGame => "Squad is starting...",
            AttachStep.MainMenu => "In the main menu - join a server",
            AttachStep.Loading => "Loading the match...",
            AttachStep.Joining => "Waiting for match data...",
            AttachStep.Settling => "Match found - attaching...",
            _ => "Looking for a match...",
        };

        public static string Pill(AttachStep step) => step switch
        {
            AttachStep.StartingGame => "Squad starting",
            AttachStep.Loading => "Loading match",
            AttachStep.Joining => "Joining match",
            AttachStep.Settling => "Attaching",
            _ => "In menu",
        };

        /// <summary>Console message for a step; null for the ones that are too brief to be worth a line.</summary>
        public static string Message(AttachStep step) => step switch
        {
            AttachStep.StartingGame => "Squad is starting...",
            AttachStep.MainMenu => "In the main menu",
            AttachStep.Loading => "Loading match...",
            AttachStep.Joining => "Joining match...",
            _ => null,
        };
    }
}
