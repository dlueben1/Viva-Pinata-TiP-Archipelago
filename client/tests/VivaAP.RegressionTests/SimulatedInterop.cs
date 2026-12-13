using System.Buffers.Binary;
using System.Collections.Concurrent;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Utils
{
    // Replaces the production logger. Setting Throw simulates a logging subsystem failure so
    // the tests can prove that diagnostics never change a policy decision or a native outcome.
    internal static class LogUtility
    {
        internal static readonly List<string> Messages = [];
        internal static readonly ConcurrentQueue<string> Warnings = new();
        internal static bool Throw;

        internal static void Warn(string message) => Warnings.Enqueue(message);

        internal static void Info(string message)
        {
            if (Throw) throw new Exception("logger unavailable");
            Messages.Add(message);
        }
    }
}

namespace VivaAP.Client.Interop
{
    // Stands in for the ReTiP native patch bridge. Patch code under test calls the same
    // PatchContext surface it uses in the game; this implementation records what happened and
    // injects the failures that a real bridge can produce.
    internal static unsafe class NativePatchInterop
    {
        // Guest memory layout used by the regression tests. Guest pointers are 32-bit,
        // and simulated guest memory uses big-endian byte order, matching the retail game.
        internal const uint Workspace = 0x10000, Controller = 0x20000, Actor = 0x80000;

        // Guest functions the production patches are allowed to call. Any other address is a
        // test-harness gap rather than a production change.
        private const uint GetLocalPlayer = 0x8252ECD0;
        private const uint AssignTutorialCursor = 0x8258AE40;
        private const uint AlertViewed = 0x825AD8E0;
        private const uint ListDestruct = 0x8220BEA0;
        private const uint Free = 0x82223DC0;
        private const uint SetBehaviour = 0x823FA500;

        internal static uint Node(int index) => 0x40000 + (uint)index * 0x100;

        internal struct GuestCall
        {
            internal uint Address, Count;
            internal fixed ulong Arguments[8];
            internal ulong Result;
        }

        private static readonly Dictionary<uint, byte> memory = [];

        internal static readonly ulong[] Gpr = new ulong[32];

        // Observation log, reset with each guest entry point.
        internal static readonly List<(uint Address, ulong[] Args)> GuestCalls = [];
        internal static readonly HashSet<uint> Freed = [], Destructed = [];
        internal static uint State, Entry;
        internal static int OriginalCalls, Reads, OwnerThread, Writes;
        internal static bool Viewed, ThrowOriginal;

        // Fault injection controls. FailGuestAfter makes the named guest function fail after
        // its observable effect, which models an interop loss between the call and its result.
        internal static Func<uint, uint, bool>? FailAccess;
        internal static HashSet<int> FailWrites = [];
        internal static uint FailGuestAfter;
        internal static bool KeepDepartureState;

        // Continuations used to model native work that a patched entry would otherwise perform.
        internal static Action? Original;
        internal static Action? AssignCursor;

        internal static void Reset(uint entry)
        {
            State = 0; Entry = entry; OriginalCalls = Reads = Writes = 0;
            Viewed = ThrowOriginal = KeepDepartureState = false;
            Original = null; AssignCursor = null;
            FailAccess = null; FailWrites.Clear(); FailGuestAfter = 0;
            Array.Clear(Gpr); memory.Clear(); GuestCalls.Clear(); Freed.Clear(); Destructed.Clear();
            LogUtility.Messages.Clear(); LogUtility.Throw = false;
            OwnerThread = Environment.CurrentManagedThreadId;
            Gpr[3] = Workspace; Put(Workspace, Controller);
        }

        internal static void Put(uint address, uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            for (uint i = 0; i < 4; ++i) memory[address + i] = bytes[(int)i];
        }

        internal static uint Get(uint address)
        {
            Span<byte> bytes = stackalloc byte[4];
            for (uint i = 0; i < 4; ++i) bytes[(int)i] = memory.GetValueOrDefault(address + i);
            return BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }

        // Builds a doubly linked Ruffian list. Pending nodes are actorless; active nodes own a
        // distinct actor whose identity tag mirrors the node tag.
        internal static void Queue(uint[] tags, bool pending)
        {
            uint sentinel = Controller + (pending ? 0xD0u : 0xC8u);
            Put(sentinel + 4, tags.Length == 0 ? 0 : Node(0));
            for (int i = 0; i < tags.Length; ++i)
            {
                uint node = Node(i);
                Put(node, i == 0 ? sentinel : Node(i - 1));
                Put(node + 4, i + 1 == tags.Length ? 0 : Node(i + 1));
                Put(node + 0x14, tags[i]);
                Put(node + 0x10, 1);
                if (!pending)
                {
                    uint actor = Actor + (uint)i * 0x2000;
                    Put(node + 8, actor);
                    Put(actor + 0x84, tags[i]);
                }
            }
        }

        internal static uint[] QueueTags(bool pending)
        {
            List<uint> tags = [];
            uint node = Get(Controller + (pending ? 0xD4u : 0xCCu));
            while (node != 0)
            {
                if (tags.Count > 256 || Freed.Contains(node)) throw new Exception("invalid list");
                tags.Add(Get(node + 0x14));
                node = Get(node + 4);
            }
            return tags.ToArray();
        }

        internal static int Access(ulong token, uint operation, uint argument, void* data, uint size)
        {
            if (token != 1 || OwnerThread != Environment.CurrentManagedThreadId)
                throw new Exception("wrong callback thread/token");
            if (FailAccess?.Invoke(operation, argument) == true) return 4;

            switch (operation)
            {
                case 1: *(ulong*)data = Gpr[argument]; break;
                case 2: Gpr[argument] = *(ulong*)data; State |= 4; break;
                case 5:
                    Reads++;
                    for (uint i = 0; i < size; ++i) ((byte*)data)[i] = memory.GetValueOrDefault(argument + i);
                    break;
                case 6:
                    // A rejected write never reaches guest memory, matching the bridge's
                    // validate-then-copy contract.
                    if (FailWrites.Contains(++Writes)) return 4;
                    State |= 4;
                    for (uint i = 0; i < size; ++i) memory[argument + i] = ((byte*)data)[i];
                    break;
                case 7:
                    if ((State & 3) != 0) throw new Exception("double original");
                    State |= 1; OriginalCalls++;
                    if (ThrowOriginal) throw new InvalidOperationException("native original failed");
                    Original?.Invoke();
                    State |= 8;
                    break;
                case 8:
                    if ((State & 3) != 0) throw new Exception("double outcome");
                    State |= 2;
                    break;
                case 9: return CallGuest(data);
                case 10: *(uint*)data = State; break;
                case 11: break; // Writable range preflight; write failures are injected at copy time.
                default: throw new Exception($"unexpected operation {operation}");
            }
            return 0;
        }

        private static int CallGuest(void* data)
        {
            State |= 4;
            var call = (GuestCall*)data;
            var arguments = new ulong[call->Count];
            for (int i = 0; i < arguments.Length; ++i) arguments[i] = call->Arguments[i];
            GuestCalls.Add((call->Address, arguments));
            call->Result = 0;

            switch (call->Address)
            {
                case GetLocalPlayer: call->Result = Get(0x83DBED50); break;
                case AssignTutorialCursor: AssignCursor?.Invoke(); break;
                case AlertViewed: call->Result = Viewed ? 1u : 0; break;
                case ListDestruct:
                    if (!Destructed.Add((uint)arguments[0] - 0x1C)) throw new Exception("double destructor");
                    break;
                case Free:
                    uint node = (uint)arguments[0];
                    if (arguments[1] != 0 || !Destructed.Contains(node) || Get(node) != 0 || Get(node + 4) != 0 ||
                        !Freed.Add(node))
                        throw new Exception("invalid pending free");
                    break;
                case SetBehaviour:
                    if (!KeepDepartureState) Put((uint)arguments[0] + 0x4C, (uint)arguments[1]);
                    break;
                default: throw new Exception($"unverified guest function {call->Address:X8}");
            }

            // The call's effect is already visible, so the caller cannot tell whether the guest
            // finished. That ambiguity is exactly what the recovery tests must handle.
            return call->Address == FailGuestAfter ? 4 : 0;
        }
    }
}
