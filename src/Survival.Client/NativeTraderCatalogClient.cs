using System.Threading;
using System.Threading.Tasks;
using EFT;
using SPT.Common.Http;

namespace TarkovSurvival.Client
{
    // Survival scope comes from the same guard as native mutation. Read through
    // the installed SPT client, retaining its existing backend/session handling.
    internal static class NativeTraderCatalogClient
    {
        internal static async Task<NativeTraderCatalogSnapshot> Fetch(GameWorld world, Player actor,
            NativeWorldTraderTasks contact, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            NativeTraderPurchasePrototype.RequireCurrent(world, actor, contact, () => true);
            string response = await RequestHandler.PostJsonAsync("/survival/trader/catalog",
                "{\"TraderId\":\"" + contact.ShopTrader + "\"}");
            // The SPT transport has no per-request cancellation argument. Never
            // accept a late response after the caller closes, dies or transits.
            cancellation.ThrowIfCancellationRequested();
            NativeTraderPurchasePrototype.RequireCurrent(world, actor, contact, () => true);
            return NativeTraderCatalogSnapshot.Parse(response);
        }
    }
}
