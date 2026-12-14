using System.Data.Common;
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
            catch (DbException exception)
            {
                // Keep recovery machine-readable, but preserve the migration
                // diagnostic for setup commands instead of hiding it.
                if (args.Length > 0
                    && string.Equals(args[0].Trim(), "recovery", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("{\"error\":\"StoreUnavailable\"}");
                }
                else
                {
                    Console.Error.WriteLine($"error: {exception.Message}");
                }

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
