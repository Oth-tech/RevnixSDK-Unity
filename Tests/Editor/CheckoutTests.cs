using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Revnix;

namespace Revnix.Tests
{
    public class CheckoutTests
    {
        private sealed class FakeHttp : IRevnixHttp
        {
            public readonly List<(string method, string url, string body)> Calls =
                new List<(string, string, string)>();
            public int Status = 200;
            public string Body = "{\"url\":\"https://checkout.stripe.com/c/pay/cs_1\"}";

            public Task<RevnixHttpResponse> Send(
                string method, string url, string jsonBody,
                IReadOnlyDictionary<string, string> headers, int timeoutMs)
            {
                Calls.Add((method, url, jsonBody));
                return Task.FromResult(new RevnixHttpResponse(Status, Body));
            }
        }

        private static RevnixClient MakeClient(FakeHttp http)
        {
            return new RevnixClient(new RevnixConfig
            {
                ApiKey = "rvx_pk_test",
                BaseUrl = "https://x",
                Http = http,
                Storage = new MemoryStorage(),
                Device = new DeviceFacts { Platform = "ios" },
            });
        }

        [Test]
        public void CheckoutPostsTheCurrentCustomerAndReturnsTheUrl()
        {
            var http = new FakeHttp();
            var client = MakeClient(http);
            client.Identify("user-1");

            var url = client.Checkout("pro_monthly", "https://app.test/ok", "https://app.test/no")
                .GetAwaiter().GetResult();

            Assert.AreEqual("https://checkout.stripe.com/c/pay/cs_1", url);
            Assert.AreEqual(1, http.Calls.Count);
            Assert.AreEqual("POST", http.Calls[0].method);
            StringAssert.EndsWith("/v1/checkout", http.Calls[0].url);
            var body = RevnixJson.ParseObject(http.Calls[0].body);
            Assert.AreEqual(client.CustomerId(), RevnixJson.GetString(body, "customerId"));
            Assert.AreEqual("pro_monthly", RevnixJson.GetString(body, "productId"));
            Assert.AreEqual("https://app.test/ok", RevnixJson.GetString(body, "successUrl"));
            Assert.AreEqual("https://app.test/no", RevnixJson.GetString(body, "cancelUrl"));
        }

        [Test]
        public void AnEmptyArgumentIsRefusedBeforeAnyRequest()
        {
            var http = new FakeHttp();
            var client = MakeClient(http);

            Assert.Throws<ArgumentException>(() =>
                client.Checkout("", "https://a.test/ok", "https://a.test/no").GetAwaiter().GetResult());
            Assert.Throws<ArgumentException>(() =>
                client.Checkout("p", "", "https://a.test/no").GetAwaiter().GetResult());
            Assert.Throws<ArgumentException>(() =>
                client.Checkout("p", "https://a.test/ok", null).GetAwaiter().GetResult());
            Assert.AreEqual(0, http.Calls.Count);
        }

        [Test]
        public void A409SurfacesTheServerMessage()
        {
            var http = new FakeHttp
            {
                Status = 409,
                Body = "{\"error\":\"This customer already has this plan.\"}",
            };
            var client = MakeClient(http);

            var err = Assert.Throws<RevnixPurchaseBlockedException>(() =>
                client.Checkout("p", "https://a.test/ok", "https://a.test/no").GetAwaiter().GetResult());
            Assert.AreEqual("This customer already has this plan.", err.Message);
        }
    }
}
