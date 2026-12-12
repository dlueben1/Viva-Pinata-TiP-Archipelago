using System.Buffers.Binary;
using VivaAP.Client.Utils;

namespace VivaAP.Client.Utils
{
    internal static class PerfProfiler { internal static void GuestAccess(uint operation) { } }
    internal static class LogUtility
    {
        internal static readonly List<string> Messages = [];
        internal static bool Throw;
        internal static readonly System.Collections.Concurrent.ConcurrentQueue<string> Warnings = new();
        internal static void Warn(string message) => Warnings.Enqueue(message);
        internal static void Info(string message) { if (Throw) throw new Exception("logger unavailable"); Messages.Add(message); }
    }
}
namespace VivaAP.Client.Interop
{
    internal static unsafe class NativePatchInterop
    {
        internal const uint Workspace = 0x10000, Controller = 0x20000, Actor = 0x80000;
        internal static uint Node(int index) => 0x40000 + (uint)index * 0x100;
        internal struct GuestCall { internal uint Address, Count; internal fixed ulong Arguments[8]; internal ulong Result; }
        private static readonly Dictionary<uint, byte> memory = [];
        internal static readonly ulong[] Gpr = new ulong[32];
        internal static readonly List<(uint Address, ulong[] Args)> GuestCalls = [];
        internal static readonly HashSet<uint> Freed = [], Destructed = [];
        internal static uint State, Entry;
        internal static int OriginalCalls, Reads, OwnerThread;
        internal static bool Viewed, ThrowOriginal;
        internal static Func<uint,uint,bool>? FailAccess;
        internal static HashSet<int> FailWrites = [];
        internal static uint FailGuestAfter;
        internal static bool KeepDepartureState;
        internal static int Writes;
        internal static Action? Original;
        internal static Action? AssignCursor;
        internal static void Reset(uint entry)
        {
            State = 0; Entry = entry; OriginalCalls = Reads = 0; Viewed = ThrowOriginal = false;
            AssignCursor = null;
            FailAccess = null; FailWrites.Clear(); Writes = 0; FailGuestAfter = 0; KeepDepartureState = false;
            Array.Clear(Gpr); memory.Clear(); GuestCalls.Clear(); Freed.Clear(); Destructed.Clear();
            LogUtility.Messages.Clear(); LogUtility.Throw = false; OwnerThread = Environment.CurrentManagedThreadId;
            Gpr[3] = Workspace; Put(Workspace, Controller);
        }
        internal static void Put(uint address, uint value)
        {
            Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            for (uint i = 0; i < 4; ++i) memory[address+i] = bytes[(int)i];
        }
        internal static uint Get(uint address)
        {
            Span<byte> bytes = stackalloc byte[4];
            for (uint i = 0; i < 4; ++i) bytes[(int)i] = memory.GetValueOrDefault(address+i);
            return BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }
        internal static void Queue(uint[] tags, bool pending)
        {
            uint sentinel = Controller + (pending ? 0xD0u : 0xC8u);
            Put(sentinel+4, tags.Length == 0 ? 0 : Node(0));
            for (int i = 0; i < tags.Length; ++i)
            {
                uint node = Node(i); Put(node, i == 0 ? sentinel : Node(i-1));
                Put(node+4, i+1 == tags.Length ? 0 : Node(i+1));
                Put(node+0x14, tags[i]); Put(node+0x10, 1);
                if (!pending) { uint actor = Actor+(uint)i*0x2000; Put(node+8,actor); Put(actor+0x84,tags[i]); }
            }
        }
        internal static uint[] QueueTags(bool pending)
        {
            List<uint> tags = []; uint node = Get(Controller + (pending ? 0xD4u : 0xCCu));
            while (node != 0)
            {
                if (tags.Count > 256 || Freed.Contains(node)) throw new Exception("invalid list");
                tags.Add(Get(node+0x14)); node = Get(node+4);
            }
            return tags.ToArray();
        }
        internal static int Access(ulong token, uint operation, uint argument, void* data, uint size)
        {
            if (token != 1 || OwnerThread != Environment.CurrentManagedThreadId) throw new Exception("wrong callback thread/token");
            if (FailAccess?.Invoke(operation, argument) == true) return 4;
            switch (operation)
            {
                case 1: *(ulong*)data = Gpr[argument]; break;
                case 2: Gpr[argument] = *(ulong*)data; State |= 4; break;
                case 5: Reads++; for (uint i = 0; i < size; ++i) ((byte*)data)[i] = memory.GetValueOrDefault(argument+i); break;
                case 6:
                    if (FailWrites.Contains(++Writes)) return 4;
                    State |= 4; for (uint i = 0; i < size; ++i) memory[argument+i] = ((byte*)data)[i]; break;
                case 7:
                    if ((State & 3) != 0) throw new Exception("double original");
                    State |= 1; OriginalCalls++;
                    if (ThrowOriginal) throw new InvalidOperationException("native original failed");
                    Original?.Invoke();
                    State |= 8; break;
                case 8:
                    if ((State & 3) != 0) throw new Exception("double outcome"); State |= 2; break;
                case 9:
                    State |= 4; var call = (GuestCall*)data; var args = new ulong[call->Count];
                    for (int i = 0; i < args.Length; ++i) args[i] = call->Arguments[i];
                    GuestCalls.Add((call->Address,args)); call->Result = 0;
                    switch (call->Address)
                    {
                        case 0x8252ECD0: call->Result = Get(0x83DBED50); break;
                        case 0x8258AE40: AssignCursor?.Invoke(); break;
                        case 0x825AD8E0: call->Result = Viewed ? 1u : 0; break;
                        case 0x8220BEA0: if (!Destructed.Add((uint)args[0]-0x1C)) throw new Exception("double destructor"); break;
                        case 0x82223DC0:
                            uint node = (uint)args[0];
                            if (args[1] != 0 || !Destructed.Contains(node) || Get(node) != 0 || Get(node+4) != 0 || !Freed.Add(node))
                                throw new Exception("invalid pending free");
                            break;
                        case 0x823FA500: if (!KeepDepartureState) Put((uint)args[0]+0x4C,(uint)args[1]); break;
                        default: throw new Exception($"unverified guest function {call->Address:X8}");
                    }
                    if (call->Address == FailGuestAfter) return 4;
                    break;
                case 10: *(uint*)data = State; break;
                case 11: break; // Writable preflight; failure injection occurs before mutation.
                default: throw new Exception($"unexpected operation {operation}");
            }
            return 0;
        }
    }
}
