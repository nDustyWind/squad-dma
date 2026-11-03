using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad
{
    public sealed class RosterPlayer
    {
        public string Name = "";
        public string Role;
        public bool Alive;
        public bool Leader;
    }

    public sealed class RosterSquad
    {
        /// <summary>The squad's number; 0 for the players who are in no squad.</summary>
        public int Id;
        public string Name;
        public bool Command;
        public List<RosterPlayer> Players = new();

        public bool Unassigned => Id == 0;
        public int AliveCount => Players.Count(p => p.Alive);
    }

    public sealed class RosterTeam
    {
        public int TeamId;
        public List<RosterSquad> Squads = new();

        public int SquadCount => Squads.Count(s => !s.Unassigned);
        public int PlayerCount => Squads.Sum(s => s.Players.Count);
    }

    /// <summary>One read of both teams. Never changed after it is published.</summary>
    public sealed class RosterSnapshot
    {
        /// <summary>Changes with every match, so what a widget remembers about squads can start over.</summary>
        public ulong Match;
        public RosterTeam Friendly, Enemy;
    }

    /// <summary>
    /// The squads of both teams with their players, read from the game state's team and squad states. It only reads
    /// while a widget keeps asking (<see cref="Request"/>, from its draw), about once a second on its own thread, so
    /// nothing is read while the roster is not on screen.
    ///
    /// A player counts as alive while the game has a soldier for them with health left: a player whose soldier is not
    /// there (dead, or not replicated to this client) reads as dead.
    /// </summary>
    public static class Roster
    {
        private const int IntervalMs = 1000;
        private const int IdleStopMs = 3000;
        private const int MaxTeams = 8;
        private const int MaxSquads = 64;
        private const int MaxSquadPlayers = 16;
        private const int MaxPlayers = 160;
        private const int NameRefreshMs = 10000;

        private static readonly object Gate = new();
        private static Thread _thread;
        private static long _lastRequest;
        private static volatile RosterSnapshot _current;

        private sealed class Cached
        {
            public string Name, Role;
            public bool Alive;
            public long NameAt;
        }

        private static readonly Dictionary<ulong, Cached> Players = new();
        private static readonly Dictionary<ulong, (string Name, long At)> SquadNames = new();
        private static ulong _match;
        private static bool _loggedText;

        public static RosterSnapshot Current => _current;

        /// <summary>Keeps the reader going for a few more seconds; starts it if it is not running.</summary>
        public static void Request()
        {
            Volatile.Write(ref _lastRequest, Environment.TickCount64);
            lock (Gate)
            {
                if (_thread is { IsAlive: true }) return;
                _thread = new Thread(Run) { IsBackground = true, Name = "Roster" };
                _thread.Start();
            }
        }

        private static void Run()
        {
            try
            {
                while (Environment.TickCount64 - Volatile.Read(ref _lastRequest) < IdleStopMs)
                {
                    try { Read(); }
                    catch (DMAShutdown) { break; }
                    catch (Exception ex) { Logger.Debug($"[Roster] {ex.Message}"); }
                    Thread.Sleep(IntervalMs);
                }
            }
            finally
            {
                lock (Gate) _thread = null;
            }
        }

        private static void Read()
        {
            var game = Memory._game;
            if (game is not { InGame: true, WorldUnstable: false })
            {
                _current = null;
                return;
            }

            ulong gameState = game.GameState;
            int localTeam = game.LocalPlayer?.TeamID ?? -1;
            if (gameState == 0 || localTeam <= 0)
            {
                _current = null;
                return;
            }

            if (gameState != _match)
            {
                _match = gameState;
                Players.Clear();
                SquadNames.Clear();
            }

            var teams = ReadTeams(gameState);
            if (teams.Count < 2)
            {
                _current = null;
                return;
            }

            var everyone = ReadPlayerStates(gameState);
            var snapshot = new RosterSnapshot { Match = gameState };
            foreach (var (id, teamState) in teams)
            {
                var team = ReadTeam(id, teamState, everyone);
                if (id == localTeam) snapshot.Friendly = team;
                else snapshot.Enemy ??= team;
            }

            // Gone players do not stay cached
            if (Players.Count > MaxPlayers * 2)
                Players.Clear();

            _current = snapshot.Friendly != null && snapshot.Enemy != null ? snapshot : null;
        }

        private static List<(int Id, ulong State)> ReadTeams(ulong gameState)
        {
            var teams = new List<(int, ulong)>();
            foreach (var arrayOffset in new[] { ASQGameState.IndexedTeamStates, ASQGameState.TeamStates })
            {
                ulong array = Memory.ReadPtr(gameState + arrayOffset);
                int count = array == 0 ? 0 : Memory.ReadValue<int>(gameState + arrayOffset + 0x8);
                if (count < 1 || count > MaxTeams) continue;

                for (int i = 0; i < count; i++)
                {
                    ulong team = Memory.ReadPtr(array + (uint)(i * 8));
                    if (team == 0) continue;
                    int id = Memory.ReadValue<int>(team + ASQTeamState.ID);
                    if (id > 0 && !teams.Any(t => t.Item1 == id))
                        teams.Add((id, team));
                }
                if (teams.Count >= 2) break;
            }
            return teams;
        }

        private static List<ulong> ReadPlayerStates(ulong gameState)
        {
            var list = new List<ulong>();
            ulong array = Memory.ReadPtr(gameState + AGameStateBase.PlayerArray);
            int count = array == 0 ? 0 : Memory.ReadValue<int>(gameState + AGameStateBase.PlayerArray + 0x8);
            if (count < 1 || count > MaxPlayers) return list;

            for (int i = 0; i < count; i++)
            {
                ulong ps = Memory.ReadPtr(array + (uint)(i * 8));
                if (ps != 0) list.Add(ps);
            }
            return list;
        }

        private static RosterTeam ReadTeam(int teamId, ulong teamState, List<ulong> everyone)
        {
            var team = new RosterTeam { TeamId = teamId };
            var placed = new HashSet<ulong>();

            foreach (var arrayOffset in new[] { ASQTeamState.IndexedSquadStates, ASQTeamState.SquadStates })
            {
                ulong array = Memory.ReadPtr(teamState + arrayOffset);
                int count = array == 0 ? 0 : Memory.ReadValue<int>(teamState + arrayOffset + 0x8);
                if (count < 1 || count > MaxSquads) continue;

                for (int i = 0; i < count; i++)
                {
                    ulong squadState = Memory.ReadPtr(array + (uint)(i * 8));
                    if (squadState == 0) continue;

                    var squad = ReadSquad(squadState, teamId, placed);
                    if (squad != null && !team.Squads.Any(s => s.Id == squad.Id))
                        team.Squads.Add(squad);
                }
                if (team.Squads.Count > 0) break;
            }
            team.Squads.Sort((a, b) => a.Id.CompareTo(b.Id));

            // Everyone on the team who is in none of the squads
            var loose = new RosterSquad { Id = 0, Name = "No squad" };
            foreach (ulong ps in everyone)
            {
                if (placed.Contains(ps)) continue;
                if (Memory.ReadValue<int>(ps + ASQPlayerState.TeamID) != teamId) continue;
                var player = ReadPlayer(ps, false);
                if (player != null) loose.Players.Add(player);
            }
            if (loose.Players.Count > 0)
            {
                loose.Players.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                team.Squads.Add(loose);
            }
            return team;
        }

        private static RosterSquad ReadSquad(ulong squadState, int teamId, HashSet<ulong> placed)
        {
            int id = Memory.ReadValue<int>(squadState + ASQSquadState.SquadId);
            int team = Memory.ReadValue<int>(squadState + ASQSquadState.TeamId);
            if (id <= 0 || id > 1000 || team != teamId) return null;

            ulong array = Memory.ReadPtr(squadState + ASQSquadState.PlayerStates);
            int count = array == 0 ? 0 : Memory.ReadValue<int>(squadState + ASQSquadState.PlayerStates + 0x8);
            if (count < 1 || count > MaxSquadPlayers) return null;

            ulong leader = Memory.ReadPtr(squadState + ASQSquadState.LeaderState);
            var squad = new RosterSquad
            {
                Id = id,
                Name = ReadSquadName(squadState),
                Command = Memory.ReadValue<byte>(squadState + ASQSquadState.IsCommandSquad) != 0,
            };

            for (int i = 0; i < count; i++)
            {
                ulong ps = Memory.ReadPtr(array + (uint)(i * 8));
                if (ps == 0 || !placed.Add(ps)) continue;
                var player = ReadPlayer(ps, ps == leader);
                if (player != null) squad.Players.Add(player);
            }
            if (squad.Players.Count == 0) return null;

            // The leader first, then by name
            squad.Players.Sort((a, b) => a.Leader != b.Leader ? (a.Leader ? -1 : 1)
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return squad;
        }

        private static RosterPlayer ReadPlayer(ulong ps, bool leader)
        {
            long now = Environment.TickCount64;
            if (!Players.TryGetValue(ps, out var cached))
                Players[ps] = cached = new Cached();

            try
            {
                if (cached.Name == null || now - cached.NameAt > NameRefreshMs)
                {
                    string name = ReadString(ps + APlayerState.PlayerNamePrivate, 96);
                    if (name != null) { cached.Name = name; cached.NameAt = now; }
                }
                cached.Role = ActorDetails.RoleName(Memory.ReadPtr(ps + ASQPlayerState.CurrentRole)) ?? cached.Role;
                cached.Alive = IsAlive(Memory.ReadPtr(ps + ASQPlayerState.Soldier));
            }
            catch (DMAShutdown) { throw; }
            catch { /* a read failed: the last values stay */ }

            if (cached.Name == null) return null;
            return new RosterPlayer { Name = cached.Name, Role = cached.Role, Alive = cached.Alive, Leader = leader };
        }

        private static bool IsAlive(ulong soldier)
        {
            if (soldier == 0) return false;
            float health = Memory.ReadValue<float>(soldier + ASQSoldier.Health);
            byte flags = Memory.ReadValue<byte>(soldier + ASQSoldier.SoldierBitFlags);
            return health > 0f && (flags & 0x01) == 0;   // bit 0: bIsDying
        }

        #region Text
        private static string ReadSquadName(ulong squadState)
        {
            long now = Environment.TickCount64;
            if (SquadNames.TryGetValue(squadState, out var known) && now - known.At < NameRefreshMs)
                return known.Name;

            string name = null;
            try { name = ReadText(squadState + ASQSquadState.Name); }
            catch (DMAShutdown) { throw; }
            catch { }

            SquadNames[squadState] = (name, now);
            return name;
        }

        /// <summary>
        /// The text of an FText. Its data object keeps the display string a little way in, as an FString of its own or
        /// behind a shared pointer depending on the engine version, so both are tried at the places it is known to be.
        /// </summary>
        private static string ReadText(ulong text)
        {
            ulong data = Memory.ReadPtr(text);
            if (data == 0) return null;

            foreach (uint at in new uint[] { 0x28, 0x08, 0x10, 0x18, 0x20, 0x30, 0x38, 0x40 })
            {
                string s = ReadString(data + at, 64);
                if (s != null) return Log(at, false, s);

                ulong shared = Memory.ReadPtr(data + at);
                if (shared > 0x10000)
                {
                    s = ReadString(shared, 64);
                    if (s != null) return Log(at, true, s);
                }
            }
            return null;
        }

        private static string Log(uint at, bool shared, string text)
        {
            if (!_loggedText)
            {
                _loggedText = true;
                Logger.Debug($"[Roster] Squad name read at +0x{at:X}{(shared ? " (shared pointer)" : "")}: \"{text}\"");
            }
            return text;
        }

        /// <summary>An FString (data pointer, count with the terminator) when it holds plain printable text.</summary>
        private static string ReadString(ulong fstring, int maxChars)
        {
            try
            {
                ulong data = Memory.ReadPtr(fstring);
                int count = Memory.ReadValue<int>(fstring + 0x8);
                if (data < 0x10000 || count < 2 || count > maxChars) return null;

                string s = System.Text.Encoding.Unicode.GetString(Memory.ReadBuffer(data, (count - 1) * 2)).Trim();
                return s.Length == 0 || s.Any(c => char.IsControl(c) || c == '�') ? null : s;
            }
            catch (DMAShutdown) { throw; }
            catch { return null; }
        }
        #endregion
    }
}
