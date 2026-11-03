using System;
using System.Collections.Generic;
using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>
    /// Switches the local player's role through the game's own SQPlayerController::RequestRole, called with
    /// UFunctionCaller. The client function builds and sends the server request itself, so the server still has
    /// the final say on whether the swap is allowed from where the player stands.
    /// </summary>
    public sealed class RoleSwap
    {
        public const string NAME = "RoleSwap";
        private const int MaxRoles = 64;

        public sealed record RoleEntry(ulong Settings, string Name);

        /// <summary>A rearm source (ammo crate / ammo bag): the object and its ISQRearmSource interface pointer.</summary>
        public sealed record RearmSource(ulong Object, ulong Interface, string Name, double Distance);
        private const int MaxActors = 200000;
        private const uint ImplementedInterfaceSize = 0x10; // UClass*, int32 PointerOffset, bool bImplementedByK2

        // UClass* -> ISQRearmSource pointer offset inside the object, null when not found
        private static readonly Dictionary<ulong, (int Offset, bool ByBlueprint)?> InterfaceCache = new();

        private readonly ulong _playerController;
        private readonly UFunctionCaller _caller;

        public RoleSwap(UFunctionCaller caller)
        {
            _playerController = caller.PlayerController;
            _caller = caller;
        }

        /// <summary>Roles of the local player's team, from the team's faction setup.</summary>
        public List<RoleEntry> GetRoles()
        {
            var roles = new List<RoleEntry>();
            try
            {
                ulong teamState = Memory.ReadPtr(_playerController + SQPlayerController.TeamState);
                ulong factionSetup = teamState == 0 ? 0 : Memory.ReadPtr(teamState + ASQTeamState.FactionSetup);
                if (factionSetup == 0) return roles;

                ulong data = Memory.ReadPtr(factionSetup + USQFactionSetup.Roles);
                int count = Memory.ReadValue<int>(factionSetup + USQFactionSetup.Roles + 0x8);
                if (data == 0 || count < 1 || count > MaxRoles) return roles;

                for (int i = 0; i < count; i++)
                {
                    ulong availability = Memory.ReadPtr(data + (uint)(i * 8));
                    ulong settings = availability == 0 ? 0 : Memory.ReadPtr(availability + USQAvailability_Role.Setting);
                    if (!IsRoleSettings(settings))
                    {
                        Logger.Error($"[{NAME}] Role {i} (0x{settings:X}) is not a SQRoleSettings, skipped");
                        continue;
                    }
                    roles.Add(new RoleEntry(settings, UObjectArray.GetObjectName(settings)));
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[{NAME}] Failed to read roles: {ex.Message}");
            }
            return roles;
        }

        /// <summary>True when the object's class chain contains SQRoleSettings.</summary>
        private static bool IsRoleSettings(ulong obj)
        {
            if (obj == 0) return false;
            try
            {
                ulong cls = Memory.ReadPtr(obj + UObject.Class);
                for (int depth = 0; depth < 16 && cls != 0; depth++)
                {
                    if (UObjectArray.GetObjectName(cls) == "SQRoleSettings") return true;
                    cls = Memory.ReadPtr(cls + UStruct.SuperStruct);
                }
            }
            catch { }
            return false;
        }

        public enum Outcome { Applied, SoldierChanged, NoChange }

        /// <summary>The local player's soldier, 0 while there is none.</summary>
        public ulong GetSoldier()
        {
            ulong playerState = Memory.ReadPtr(_playerController + Controller.PlayerState);
            return playerState == 0 ? 0 : Memory.ReadPtr(playerState + ASQPlayerState.Soldier);
        }

        /// <summary>
        /// Polls until the role shows up on the player state or the soldier is replaced. A role change can
        /// rebuild the soldier, which also drops the player out of the usual states for a moment, so a changed
        /// soldier counts as "the request is being applied", not as a failure.
        /// </summary>
        public Outcome WaitForRoleChange(ulong role, ulong soldierBefore, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Thread.Sleep(100);
                var (current, deploy) = GetPlayerRoles();
                if (current == role || deploy == role) return Outcome.Applied;
                if (GetSoldier() != soldierBefore) return Outcome.SoldierChanged;
            }
            return Outcome.NoChange;
        }

        /// <summary>Current and deploy role of the local player, as role settings pointers.</summary>
        public (ulong Current, ulong Deploy) GetPlayerRoles()
        {
            ulong playerState = Memory.ReadPtr(_playerController + Controller.PlayerState);
            if (playerState == 0) return (0, 0);
            return (Memory.ReadPtr(playerState + ASQPlayerState.CurrentRole),
                    Memory.ReadPtr(playerState + ASQPlayerState.DeployRole));
        }

        /// <summary>
        /// Friendly ammo crates and ammo bags in the level, nearest first. This is the source the in-game
        /// "switch role at an ammo crate" action uses, as opposed to the spawn menu that RequestRole serves.
        /// </summary>
        public List<RearmSource> FindRearmSources(ulong persistentLevel)
        {
            var found = new List<RearmSource>();
            try
            {
                ulong playerState = Memory.ReadPtr(_playerController + Controller.PlayerState);
                int localTeam = playerState == 0 ? -1 : Memory.ReadValue<int>(playerState + ASQPlayerState.TeamID);
                var origin = GetPawnLocation();

                var crates = LevelScan.FindActors(persistentLevel, "RearmSource",
                    name => name == "SQDeployableAmmoBag" || name.Contains("Ammocrate", StringComparison.OrdinalIgnoreCase));

                foreach (ulong actor in crates)
                {
                    int team = Memory.ReadValue<int>(actor + SQDeployable.Team);
                    if (localTeam > 0 && team != localTeam) continue;

                    var iface = ResolveInterface(actor, Memory.ReadPtr(actor + UObject.Class));
                    if (iface == null) continue;

                    found.Add(new RearmSource(actor, iface.Value, UObjectArray.GetObjectName(actor), DistanceTo(actor, origin)));
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[{NAME}] Failed to find rearm sources: {ex.Message}");
            }
            found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            return found;
        }

        /// <summary>
        /// Calls RequestRoleRearm(role, source). Same layout as the SDK params: role (8), TScriptInterface
        /// {object, interface} (16), bool return (1), padded to 32.
        /// </summary>
        public bool RequestRearm(ulong roleSettings, RearmSource source)
        {
            if (_caller == null) return false;
            if (!IsRoleSettings(roleSettings))
            {
                Logger.Error($"[{NAME}] 0x{roleSettings:X} is not a SQRoleSettings, not calling");
                return false;
            }
            Logger.Info($"[{NAME}] RequestRoleRearm({UObjectArray.GetObjectName(roleSettings)}, {source.Name})");
            return _caller.CallOnController("RequestRoleRearm", UFunctionCaller.PackParms(roleSettings, source.Object, source.Interface, false));
        }


        /// <summary>
        /// Finds ISQRearmSource in the UClass interface list of the class or one of its parents. The list's
        /// offset moves between engine builds, so the UClass is scanned for a TArray whose entries point at the
        /// SQRearmSource class. A blueprint implemented interface has no native pointer, the game leaves it null.
        /// </summary>
        private static ulong? ResolveInterface(ulong obj, ulong cls)
        {
            if (!InterfaceCache.TryGetValue(cls, out var entry))
            {
                entry = FindInterfaceEntry(cls);
                InterfaceCache[cls] = entry;
            }
            if (entry == null) return null;
            return entry.Value.ByBlueprint ? 0UL : obj + (ulong)entry.Value.Offset;
        }

        private static (int Offset, bool ByBlueprint)? FindInterfaceEntry(ulong cls)
        {
            try
            {
                ulong c = cls;
                for (int depth = 0; depth < 16 && c != 0; depth++)
                {
                    // UStruct ends around 0xB0, UClass adds the interface array somewhere in the next ~0x150 bytes
                    var buf = Memory.ReadBuffer(c + 0xB0, 0x160).ToArray();
                    for (int off = 0; off + 16 <= buf.Length; off += 8)
                    {
                        ulong data = BitConverter.ToUInt64(buf, off);
                        int num = BitConverter.ToInt32(buf, off + 8);
                        int max = BitConverter.ToInt32(buf, off + 12);
                        if (data < 0x10000 || num < 1 || num > 32 || max < num || max > 256) continue;

                        for (int i = 0; i < num; i++)
                        {
                            ulong entryAddr = data + (ulong)(i * ImplementedInterfaceSize);
                            ulong ifaceClass;
                            try { ifaceClass = Memory.ReadPtr(entryAddr); } catch { break; }
                            if (ifaceClass == 0) break;
                            string name;
                            try { name = UObjectArray.GetObjectName(ifaceClass); } catch { break; }
                            if (name != "SQRearmSource") continue;

                            int pointerOffset = Memory.ReadValue<int>(entryAddr + 8);
                            bool byBlueprint = Memory.ReadValue<byte>(entryAddr + 12) != 0;
                            return (pointerOffset, byBlueprint);
                        }
                    }
                    c = Memory.ReadPtr(c + UStruct.SuperStruct);
                }
            }
            catch { }
            return null;
        }

        private (double X, double Y, double Z)? GetPawnLocation()
        {
            try
            {
                ulong playerState = Memory.ReadPtr(_playerController + Controller.PlayerState);
                ulong soldier = playerState == 0 ? 0 : Memory.ReadPtr(playerState + ASQPlayerState.Soldier);
                return soldier == 0 ? null : ActorLocation(soldier);
            }
            catch { return null; }
        }

        private static (double X, double Y, double Z)? ActorLocation(ulong actor)
        {
            ulong root = Memory.ReadPtr(actor + Offsets.Actor.RootComponent);
            if (root == 0) return null;
            var buf = Memory.ReadBuffer(root + USceneComponent.RelativeLocation, 24);
            return (BitConverter.ToDouble(buf.Slice(0, 8)), BitConverter.ToDouble(buf.Slice(8, 8)), BitConverter.ToDouble(buf.Slice(16, 8)));
        }

        private static double DistanceTo(ulong actor, (double X, double Y, double Z)? origin)
        {
            if (origin == null) return 0;
            try
            {
                var p = ActorLocation(actor);
                if (p == null) return double.MaxValue;
                double dx = p.Value.X - origin.Value.X, dy = p.Value.Y - origin.Value.Y, dz = p.Value.Z - origin.Value.Z;
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            catch { return double.MaxValue; }
        }
    }
}
