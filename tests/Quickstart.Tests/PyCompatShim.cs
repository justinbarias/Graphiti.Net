// GraphitiFakes.cs of the end-to-end tests records the place of each model call with Asyncio.IsOnLoop, an internal member of
// Graphiti.Net.PyCompat. That assembly shows its internals to the end-to-end tests, not to this project, and these tests do
// not read the place. This type gives the linked file a value, so the file is reused as it is and not copied.
namespace Graphiti.PyCompat;

internal static class Asyncio
{
    /// <summary>Gets false: the tests of the example do not read the place of a model call.</summary>
    internal static bool IsOnLoop => false;
}
