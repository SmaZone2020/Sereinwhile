using Sereinwhile.Admin;
using Sereinwhile.ControlPlane;

return await ProgramEntry.RunAsync(args).ConfigureAwait(false);

namespace Sereinwhile.Admin
{
    internal static class ProgramEntry
    {
        public static async Task<int> RunAsync(string[] args)
        {
            try
            {
                return await AdminCli.RunAsync(args).ConfigureAwait(false);
            }
            catch (AdminUsageException exception)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 2;
            }
            catch (AgentControlStoreException exception)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 1;
            }
            catch (InvalidOperationException exception)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 1;
            }
            catch (ArgumentException exception)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 2;
            }
        }
    }
}
