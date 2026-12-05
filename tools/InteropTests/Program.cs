using UnrealSharp;

int checks = 0;
void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
    checks++;
}

int[] array = [1, 2, 3];
List<int> list = [4, 5, 6];
Check(ReferenceEquals(MarshallingCollection.AsIndexed(array), array), "Arrays borrow indexed input without copying");
Check(ReferenceEquals(MarshallingCollection.AsIndexed(list), list), "Standard List borrows indexed input without copying");
Check(ReferenceEquals(MarshallingCollection.AsIndexed(Array.Empty<int>()), Array.Empty<int>()), "Empty arrays retain their allocation-free path");

int enumerations = 0;
IEnumerable<int> Once()
{
    if (++enumerations > 1) throw new InvalidOperationException("Repeated enumeration");
    yield return 7; yield return 8;
}
IList<int> materialized = MarshallingCollection.AsIndexed(Once());
Check(enumerations == 1 && materialized.SequenceEqual([7, 8]), "Lazy input is materialized once in order");
int[] backing = [10, 11];
IList<int> snapshot = MarshallingCollection.AsIndexed(Array.AsReadOnly(backing));
backing[0] = 99;
Check(snapshot[0] == 10, "Custom/read-only input preserves snapshot semantics");
var derived = new DerivedList { 12, 13 };
Check(!ReferenceEquals(MarshallingCollection.AsIndexed(derived), derived), "Derived List inputs retain materialization semantics");

for (int i = 0; i < 100; i++) { MarshallingCollection.AsIndexed(array); MarshallingCollection.AsIndexed(list); }
long start = GC.GetAllocatedBytesForCurrentThread();
int sink = 0;
for (int i = 0; i < 10_000; i++)
    sink += MarshallingCollection.AsIndexed(array)[0] + MarshallingCollection.AsIndexed(list)[0];
long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
GC.KeepAlive(sink);
Check(allocated == 0, "Repeated array/List adaptation allocates zero managed bytes");
Console.WriteLine($"all {checks} interop checks passed");

sealed class DerivedList : List<int>;
