using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Revnix.Unity.UI
{
    public sealed class RevnixCustomerCenterOptions
    {
        public RevnixClient Client;

        public Action OnClose;

        public Func<string, Task<bool>> OnPurchase;

        public Func<Task<int>> OnRestore;

        public Func<PlacementResolution, List<RevnixPaywallPackage>> Packages;
    }
}
