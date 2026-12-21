using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Revnix;

namespace Revnix.Tests
{
    public class RedeemWebPurchaseTests
    {
        private static readonly string Code = "rvx_web_" + string.Concat(System.Linq.Enumerable.Repeat("a1", 16));

        private sealed class FakeHttp : IRevnixHttp
        {
            public readonly List<(string method, string url, string body)> Calls =
                new List<(string, string, string)>();
            public readonly Queue<(int status, string body)> Once = new Queue<(int, string)>();
            public int Status = 200;
            public string Body = "{\"customerId\":\"rvx_anon_x\",\"redeemed\":true}";

            public Task<RevnixHttpResponse> Send(
                string method, string url, string jsonBody,
                IReadOnlyDictionary<string, string> headers, int timeoutMs)
            {
                Calls.Add((method, url, jsonBody));
                if (url.Contains("/entitlements")) return Task.FromResult(new RevnixHttpResponse(500, "{}"));
                var (status, body) = Once.Count > 0 ? Once.Dequeue() : (Status, Body);
                return Task.FromResult(new RevnixHttpResponse(status, body));
            }
        }

        private static RevnixClient MakeClient(
            FakeHttp http, int delays = 0, List<RevnixDiagnostic> diagnostics = null)
        {
            var schedule = new List<TimeSpan>();
            for (var i = 0; i < delays; i++) schedule.Add(TimeSpan.FromMilliseconds(1));
            return new RevnixClient(new RevnixConfig
            {
                ApiKey = "rvx_pk_test",
                BaseUrl = "https://x",
                Http = http,
                Storage = new MemoryStorage(),
                Device = new DeviceFacts { Platform = "ios" },
                ReadYourWritesDelays = schedule,
                Delay = _ => Task.CompletedTask,
                OnDiagnostic = d => diagnostics?.Add(d),
            });
        }

        private static int RedeemCalls(FakeHttp http) =>
            http.Calls.FindAll(c => c.url.EndsWith("/v1/web-purchases/redeem")).Count;

        [Test]
        public void PostsTheCodeFromTheOpeningLink()
        {
            var http = new FakeHttp();
            var client = MakeClient(http);
            var cid = client.CustomerId();

            Assert.IsTrue(client.RedeemWebPurchase("northwind://open?revnix_web=" + Code).GetAwaiter().GetResult());

            Assert.AreEqual(1, http.Calls.Count);
            Assert.AreEqual("POST", http.Calls[0].method);
            StringAssert.EndsWith("/v1/web-purchases/redeem", http.Calls[0].url);
            var body = RevnixJson.ParseObject(http.Calls[0].body);
            Assert.AreEqual(cid, RevnixJson.GetString(body, "customerId"));
            Assert.AreEqual(Code, RevnixJson.GetString(body, "code"));
        }

        [Test]
        public void ReadsABareOrEncodedCode()
        {
            Assert.AreEqual(Code, RevnixClient.WebPurchaseCode(" " + Code + " "));
            Assert.AreEqual(Code, RevnixClient.WebPurchaseCode("https://a.test/o#revnix_web=" + Code.Replace("_", "%5F")));
            Assert.AreEqual(Code, RevnixClient.WebPurchaseCode("myapp://open?x=1&revnix_web=" + Code + "&y=2"));
        }

        [Test]
        public void WithoutACodeIsFalseAndSendsNothing()
        {
            var http = new FakeHttp();
            var client = MakeClient(http);
            foreach (var input in new[]
            {
                "northwind://open", "northwind://open?revnix_web=cust-1",
                "northwind://open?revnix_web=%E0%A4", "", null, "rvx_anon_1",
            })
            {
                Assert.IsFalse(client.RedeemWebPurchase(input).GetAwaiter().GetResult(), input ?? "null");
            }
            Assert.AreEqual(0, http.Calls.Count);
        }

        [Test]
        public void AdoptsTheServersCanonicalId()
        {
            var http = new FakeHttp { Body = "{\"customerId\":\"user-42\",\"redeemed\":false}" };
            var client = MakeClient(http);
            client.CustomerId();

            Assert.IsTrue(client.RedeemWebPurchase(Code).GetAwaiter().GetResult());

            Assert.AreEqual("user-42", client.CustomerId());
        }

        [Test]
        public void A409SurfacesAndKeepsTheCustomer()
        {
            var http = new FakeHttp
            {
                Status = 409,
                Body = "{\"error\":\"This web purchase is already linked to another account.\"}",
            };
            var client = MakeClient(http, delays: 1);
            var before = client.CustomerId();

            var err = Assert.Throws<RevnixPurchaseBlockedException>(() =>
                client.RedeemWebPurchase(Code).GetAwaiter().GetResult());

            StringAssert.Contains("already linked to another account", err.Message);
            Assert.AreEqual(1, RedeemCalls(http));
            Assert.AreEqual(before, client.CustomerId());
        }

        [Test]
        public void RetriesA404OnTheDelaysThenThrows()
        {
            const string notYet = "{\"error\":\"No web purchase was found for this code.\"}";
            var later = new FakeHttp();
            later.Once.Enqueue((404, notYet));
            Assert.IsTrue(MakeClient(later, delays: 2).RedeemWebPurchase(Code).GetAwaiter().GetResult());
            Assert.AreEqual(2, RedeemCalls(later));

            var never = new FakeHttp { Status = 404, Body = notYet };
            Assert.Throws<RevnixNotFoundException>(() =>
                MakeClient(never, delays: 2).RedeemWebPurchase(Code).GetAwaiter().GetResult());
            Assert.AreEqual(3, RedeemCalls(never));
        }

        [Test]
        public void AFailedEntitlementWaitGoesToDiagnosticsOnly()
        {
            var http = new FakeHttp { Body = "{\"customerId\":\"rvx_anon_x\",\"redeemed\":true,\"seq\":9}" };
            var diagnostics = new List<RevnixDiagnostic>();
            var client = MakeClient(http, delays: 1, diagnostics: diagnostics);

            Assert.IsTrue(client.RedeemWebPurchase(Code).GetAwaiter().GetResult());

            Assert.IsTrue(http.Calls.Exists(c => c.url.Contains("/entitlements")));
            Assert.IsTrue(diagnostics.Exists(d => d.Op == "redeemWebPurchase"));
        }
    }
}
