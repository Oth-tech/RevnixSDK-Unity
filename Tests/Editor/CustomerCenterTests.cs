using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Revnix;

namespace Revnix.Tests
{
    public class CustomerCenterTests
    {
        private sealed class ConfigHttp : IRevnixHttp
        {
            public int Status = 200;
            public string Body;
            public int Calls;

            public Task<RevnixHttpResponse> Send(
                string method, string url, string jsonBody,
                IReadOnlyDictionary<string, string> headers, int timeoutMs)
            {
                Calls++;
                return Task.FromResult(new RevnixHttpResponse(Status, Body));
            }
        }

        private static RevnixClient Client(ConfigHttp http) => new RevnixClient(new RevnixConfig
        {
            ApiKey = "rvx_pk_test",
            BaseUrl = "https://x",
            Http = http,
            Storage = new MemoryStorage(),
        });

        [Test]
        public void ParsesCancelReasons()
        {
            var parsed = RevnixImplicitConfig.Parse(
                "{\"revision\":3,\"implicitPlacements\":[\"session_start\"],\"flags\":{},\"cancelReasons\":[" +
                "{\"id\":\"too_expensive\",\"label\":\"It costs too much\",\"placementKey\":\"cancel_discount\"}," +
                "{\"id\":\"other\",\"label\":\"Something else\"}]}");
            Assert.IsTrue(parsed.Keys.Contains("session_start"));
            var reasons = parsed.CancelReasons;
            Assert.AreEqual(2, reasons.Count);
            Assert.AreEqual("too_expensive", reasons[0].Id);
            Assert.AreEqual("It costs too much", reasons[0].Label);
            Assert.AreEqual("cancel_discount", reasons[0].PlacementKey);
            Assert.AreEqual("other", reasons[1].Id);
            Assert.IsNull(reasons[1].PlacementKey);
        }

        [Test]
        public void MissingCancelReasonsIsEmpty()
        {
            Assert.AreEqual(0, RevnixImplicitConfig.Parse("{\"revision\":3,\"implicitPlacements\":[]}").CancelReasons.Count);
            Assert.AreEqual(0, RevnixImplicitConfig.Parse("not json").CancelReasons.Count);
        }

        [Test]
        public void DropsBadIdsAndEmptyLabels()
        {
            var reasons = RevnixImplicitConfig.Parse(
                "{\"cancelReasons\":[" +
                "{\"id\":\"Too-Expensive\",\"label\":\"Bad id\"}," +
                "{\"id\":\"" + new string('a', 33) + "\",\"label\":\"Too long\"}," +
                "{\"label\":\"No id\"}," +
                "{\"id\":\"empty\",\"label\":\"\"}," +
                "{\"id\":\"no_label\"}," +
                "\"not_an_object\"," +
                "{\"id\":\"ok\\n\",\"label\":\"Newline\"}," +
                "{\"id\":\"ok_1\",\"label\":\"Fine\",\"placementKey\":\"\"}]}").CancelReasons;
            Assert.AreEqual(1, reasons.Count);
            Assert.AreEqual("ok_1", reasons[0].Id);
            Assert.IsNull(reasons[0].PlacementKey);
        }

        [Test]
        public void MalformedCancelReasonsKeepsKeys()
        {
            var parsed = RevnixImplicitConfig.Parse("{\"implicitPlacements\":[\"app_launch\"],\"cancelReasons\":\"x\"}");
            Assert.IsTrue(parsed.Keys.Contains("app_launch"));
            Assert.AreEqual(0, parsed.CancelReasons.Count);
        }

        [Test]
        public void ClientReadsReasonsFromConfigAndAnswersEmptyOnFailure()
        {
            var http = new ConfigHttp { Body = "{\"cancelReasons\":[{\"id\":\"other\",\"label\":\"Something else\"}]}" };
            var client = Client(http);
            Assert.AreEqual("other", client.CancelReasons().GetAwaiter().GetResult()[0].Id);
            client.CancelReasons().GetAwaiter().GetResult();
            Assert.AreEqual(1, http.Calls);

            var failing = new ConfigHttp { Status = 400, Body = "{\"error\":\"bad\"}" };
            Assert.AreEqual(0, Client(failing).CancelReasons().GetAwaiter().GetResult().Count);
        }

        [Test]
        public void CancelEventNames()
        {
            Assert.AreEqual("cancel_started", CancelReason.EventName("started"));
            Assert.AreEqual("cancel_reason_too_expensive", CancelReason.EventName("reason", "too_expensive"));
            Assert.AreEqual("cancel_saved_other", CancelReason.EventName("saved", "other"));
            Assert.AreEqual("cancel_left_other", CancelReason.EventName("left", "other"));
        }

        [Test]
        public void ManageSubscriptionsUrls()
        {
            Assert.AreEqual(
                "https://apps.apple.com/account/subscriptions",
                RevnixClient.ManageSubscriptionsUrl("ios", "com.example.game"));
            Assert.AreEqual(
                "https://play.google.com/store/account/subscriptions?package=com.example.game",
                RevnixClient.ManageSubscriptionsUrl("android", "com.example.game"));
            Assert.AreEqual(
                "https://play.google.com/store/account/subscriptions?package=com.example.game&sku=pro_monthly",
                RevnixClient.ManageSubscriptionsUrl("android", "com.example.game", "pro_monthly"));
            Assert.IsNull(RevnixClient.ManageSubscriptionsUrl("macos", "com.example.game"));
            Assert.IsNull(RevnixClient.ManageSubscriptionsUrl("webgl", "com.example.game"));
        }
    }
}
