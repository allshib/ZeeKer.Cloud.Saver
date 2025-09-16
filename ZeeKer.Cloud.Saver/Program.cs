using ZeeKer.Cloud.Saver;
using ZeeKer.Cloud.Saver.Core.Models;

var opts = Options.Parse(args);
if (!opts.IsValid(out var why))
{
    Console.Error.WriteLine("\n[!] " + why + "\n");
    Options.PrintHelp();
    return 2;
}

using var sync = new WebdavSyncronizer();

await sync.Sync(opts, CancellationToken.None);

return 0;
