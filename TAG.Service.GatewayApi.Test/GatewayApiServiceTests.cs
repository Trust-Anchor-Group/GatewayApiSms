using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using Waher.IoTGateway;
using Waher.Networking.HTTP;
using Waher.Runtime.Inventory;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// Tests the service module, its configuration, and the settings page.
	/// </summary>
	[TestClass]
	[DoNotParallelize]
	public sealed class GatewayApiServiceTests
	{
		[TestInitialize]
		public Task TestInitialize() => TestEnvironment.Reset();

		/// <summary>
		/// The page where codes are entered is available while the module is running.
		/// </summary>
		[TestMethod]
		public async Task Test_01_StopAndStart()
		{
			TestLogin Login = await TestLogin.Start();
			IModule Module = Types.Modules.Single((Module) => Module is GatewayApiService);

			Assert.IsTrue((await Login.OpenPage()).HasForm);

			await Module.Stop();

			try
			{
				LoginPage Page = await Login.OpenPage();

				Assert.AreEqual(HttpStatusCode.NotFound, Page.StatusCode);
				Assert.DoesNotContain("Magic Link", Page.Html);
			}
			finally
			{
				await Module.Start();
			}

			Assert.IsTrue((await Login.OpenPage()).HasForm);
			Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
		}

		/// <summary>
		/// Messages cannot be sent before the service has been configured.
		/// </summary>
		[TestMethod]
		public async Task Test_02_NotConfigured()
		{
			string Number = TestLogin.CreateNumber();

			await GatewayApiService.SendSMS("Test", "Testing", Number);
			Assert.AreEqual("Testing", FakeGatewayApi.GetMessages(Number).Single().Text);

			await TestEnvironment.Configure(ApiKey: string.Empty);

			await Assert.ThrowsExactlyAsync<ServiceUnavailableException>(() => GatewayApiService.SendSMS("Test", "Testing", Number));
			Assert.AreEqual(1, FakeGatewayApi.NrMessages);
		}

		/// <summary>
		/// The sender of messages with login codes can be changed on the settings page. Only administrators can open it.
		/// </summary>
		[TestMethod]
		public async Task Test_03_Settings()
		{
			const string Page = "/GatewayAPI/Settings.md";
			const string Field = "<input type=\"text\" id=\"LoginSender\" name=\"LoginSender\" value=\"([^\"]*)\"";

			using IDisposable Registration = TestEnvironment.Register(new TestLoginResource());
			using HttpClient Browser = TestEnvironment.CreateBrowser();

			using (HttpResponseMessage NotLoggedIn = await Browser.GetAsync(Page))
			{
				Assert.AreNotEqual(HttpStatusCode.OK, NotLoggedIn.StatusCode);
			}

			await Browser.GetStringAsync(TestLoginResource.Name);

			foreach (string Sender in new string[] { "MyCompany", "\"><b>{40+2}</b>", "" })
			{
				using FormUrlEncodedContent Form = new(new Dictionary<string, string>()
				{
					{ "ApiKey", "TestKey" },
					{ "ApiSecret", "TestSecret" },
					{ "ApiToken", "TestToken" },
					{ "LoginSender", Sender },
					{ "TestSender", string.Empty },
					{ "TestRecipient", string.Empty },
					{ "TestMessage", string.Empty }
				});
				using HttpResponseMessage Saved = await Browser.PostAsync(Page, Form);

				Assert.AreEqual(HttpStatusCode.SeeOther, Saved.StatusCode);

				string Html = await Browser.GetStringAsync(Page);

				Assert.AreEqual(Sender, WebUtility.HtmlDecode(Regex.Match(Html, Field).Groups[1].Value));
				Assert.AreEqual(Sender.Length == 0 ? "Neuron" : Sender, (await TestLogin.Start()).Message.Sender);
			}
		}

		/// <summary>
		/// All pages of the service are included when it is installed.
		/// </summary>
		[TestMethod]
		public void Test_04_Manifest()
		{
			XmlDocument Manifest = new();
			Manifest.Load(Path.Combine(AppContext.BaseDirectory, "TAG.Service.GatewayApi.manifest"));

			string[] Included = [.. Manifest.GetElementsByTagName("Content").Cast<XmlElement>().Select((File) => File.GetAttribute("fileName")).Order()];
			string[] Files = [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Root", "GatewayAPI")).Select(Path.GetFileName).Order()!];

			Assert.AreSequenceEqual(Files, Included);
		}

		/// <summary>
		/// Logs in a user with all privileges in the browser.
		/// </summary>
		private sealed class TestLoginResource() : HttpSynchronousResource(Name), IHttpGetMethod
		{
			public const string Name = "/TestLogin";

			public override bool HandlesSubPaths => false;
			public override bool UserSessions => true;
			public bool AllowsGET => true;

			public async Task GET(HttpRequest Request, HttpResponse Response)
			{
				Request.Session["User"] = new TestUser();
				await Response.Return("Logged in.");
			}
		}
	}
}
