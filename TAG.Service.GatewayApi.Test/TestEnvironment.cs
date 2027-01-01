using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Paiwise;
using Waher.Content;
using Waher.Content.Html;
using Waher.Content.Markdown;
using Waher.Content.Markdown.Web;
using Waher.Content.Posters;
using Waher.Events;
using Waher.Events.Console;
using Waher.IoTGateway;
using Waher.Networking.HTTP;
using Waher.Persistence;
using Waher.Persistence.Files;
using Waher.Persistence.Serialization;
using Waher.Runtime.Inventory;
using Waher.Runtime.Settings;
using Waher.Script;
using Waher.Script.Content.Functions.Encoding;
using Waher.Script.Persistence.Functions;
using Waher.Security.LoginMonitor;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// The environment the service runs in during the tests: A web server and a database, but no IoT Broker. No SMS messages are sent, see
	/// <see cref="FakeGatewayApi"/>.
	/// </summary>
	[TestClass]
	public static class TestEnvironment
	{
		/// <summary>
		/// Address of browsers used in the tests.
		/// </summary>
		public const string BrowserAddress = "127.0.0.1";

		/// <summary>
		/// For how long the tests wait for something that is expected to happen.
		/// </summary>
		public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

		private static readonly string dataFolder = Path.Combine(AppContext.BaseDirectory, "Data") + Path.DirectorySeparatorChar;
		private static readonly string rootFolder = Path.Combine(AppContext.BaseDirectory, "Root") + Path.DirectorySeparatorChar;
		private static readonly int port = GetFreePort();
		private static readonly EventCollector auditedEvents = new();

		private static FilesProvider? filesProvider = null;
		private static ConsoleEventSink? consoleEventSink = null;
		private static LoginAuditor? loginAuditor = null;
		private static HttpServer? webServer = null;

		/// <summary>
		/// Events that have been logged during the current test.
		/// </summary>
		public static EventCollector Events { get; } = new();

		[AssemblyInitialize]
		public static async Task AssemblyInitialize(TestContext _)
		{
			Types.Initialize(
				typeof(TestEnvironment).Assembly,
				typeof(GatewayApiService).Assembly,
				typeof(IRemoteAuthenticator).Assembly,
				typeof(InternetContent).Assembly,
				typeof(HtmlCodec).Assembly,
				typeof(MarkdownCodec).Assembly,
				typeof(MarkdownToHtmlConverter).Assembly,
				typeof(HttpServer).Assembly,
				typeof(Gateway).Assembly,
				typeof(Database).Assembly,
				typeof(FilesProvider).Assembly,
				typeof(ObjectSerializer).Assembly,
				typeof(RuntimeSettings).Assembly,
				typeof(LoginAuditor).Assembly,
				typeof(Expression).Assembly,
				typeof(HtmlAttributeEncode).Assembly,
				typeof(GetSetting).Assembly);

			// SMS messages cost money, and reach real people. The tests only run if messages cannot leave the computer.

			foreach (string Url in new string[] { "https://gatewayapi.com/rest/mtsms", "https://gatewayapi.eu/rest/mtsms" })
			{
				Assert.IsTrue(InternetContent.CanPost(new Uri(Url), out Grade _, out IContentPoster Poster));
				Assert.IsInstanceOfType<FakeGatewayApi>(Poster);
			}

			// Event sinks receive events in the order they are registered. Tests do not have to wait for events, if their collector is first.

			Log.Register(Events);
			Log.Register(consoleEventSink = new ConsoleEventSink(false));

			filesProvider = await FilesProvider.CreateAsync(dataFolder, "Default", 8192, 1000, 8192, Encoding.UTF8, 10000, false);
			Database.Register(filesProvider);

			// The gateway uses the same limits by default.

			loginAuditor = new LoginAuditor("Login Auditor",
				new LoginInterval(5, TimeSpan.FromHours(1)),
				new LoginInterval(2, TimeSpan.FromDays(1)),
				new LoginInterval(2, TimeSpan.FromDays(7)),
				new LoginInterval(2, TimeSpan.MaxValue));

			Log.Register(loginAuditor);
			Log.Register(auditedEvents);

			typeof(Gateway).GetField("loginAuditor", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, loginAuditor);

			HttpFolderResource Root = new(string.Empty, rootFolder, false, false, true, true);

			MarkdownCodec.AllowRawEncoding(false, true);
			HttpFolderResource.ProtectContentType(MarkdownCodec.ContentType);
			MarkdownToHtmlConverter.RootFolder = rootFolder;
			Root.AllowTypeConversion();

			webServer = new HttpServer(port);
			webServer.Register(Root);
			webServer.Register(new ClientEventsWebSocket());

			Types.SetModuleParameter("AppData", dataFolder);
			Types.SetModuleParameter("Root", rootFolder);
			Types.SetModuleParameter("HTTP", webServer);

			Assert.IsTrue(await Types.StartAllModules(60000));
		}

		[AssemblyCleanup]
		public static async Task AssemblyCleanup()
		{
			await Types.StopAllModules();

			if (webServer is not null)
			{
				await webServer.DisposeAsync();
				webServer = null;
			}

			if (filesProvider is not null)
			{
				await filesProvider.DisposeAsync();
				filesProvider = null;
			}

			if (loginAuditor is not null)
			{
				Log.Unregister(loginAuditor);
				loginAuditor = null;
			}

			if (consoleEventSink is not null)
			{
				Log.Unregister(consoleEventSink);
				consoleEventSink = null;
			}

			Log.Unregister(Events);
			Log.Unregister(auditedEvents);
		}

		/// <summary>
		/// Is called before each test, so that it does not depend on what has happened before.
		/// </summary>
		public static async Task Reset()
		{
			await WaitForLoginAuditor();
			await loginAuditor!.UnblockAndReset(BrowserAddress);
			await Configure();

			Events.Clear();
			auditedEvents.Clear();
			FakeGatewayApi.Reset();
		}

		/// <summary>
		/// Failed logins are counted in the background. Waits until all failed logins have been counted.
		/// </summary>
		public static Task WaitForLoginAuditor()
		{
			return WaitUntil(() => auditedEvents.GetEvents("LoginFailure").Length == Events.GetEvents("LoginFailure").Length);
		}

		/// <summary>
		/// Configures the service.
		/// </summary>
		/// <param name="ApiKey">Key. An empty key means the service is not configured.</param>
		/// <param name="Europe">If the European server is used.</param>
		/// <param name="LoginSender">Sender of messages with login codes. If empty, the default sender is used.</param>
		public static async Task Configure(string ApiKey = "TestKey", bool Europe = false, string LoginSender = "")
		{
			string Prefix = typeof(ServiceConfiguration).Namespace + ".";

			await RuntimeSettings.SetAsync(Prefix + nameof(ServiceConfiguration.ApiKey), ApiKey);
			await RuntimeSettings.SetAsync(Prefix + nameof(ServiceConfiguration.ApiSecret), "TestSecret");
			await RuntimeSettings.SetAsync(Prefix + nameof(ServiceConfiguration.ApiToken), "TestToken");
			await RuntimeSettings.SetAsync(Prefix + nameof(ServiceConfiguration.ApiEurope), Europe);
			await RuntimeSettings.SetAsync(Prefix + nameof(ServiceConfiguration.LoginSender), LoginSender);

			ServiceConfiguration.InvalidateCurrent();
		}

		/// <summary>
		/// Registers a web resource, until the object returned is disposed.
		/// </summary>
		/// <param name="Resource">Resource</param>
		public static IDisposable Register(HttpResource Resource)
		{
			webServer!.Register(Resource);
			return new Registration(() => webServer.Unregister(Resource));
		}

		/// <summary>
		/// Creates a browser. It remembers cookies, but does not follow redirections.
		/// </summary>
		public static HttpClient CreateBrowser()
		{
			HttpClient Result = new(new HttpClientHandler() { AllowAutoRedirect = false })
			{
				BaseAddress = CreateUrl("/"),
				Timeout = MaxWait
			};

			Result.DefaultRequestHeaders.Add("Accept", "text/html,*/*;q=0.8");

			return Result;
		}

		/// <summary>
		/// Creates a URL to a resource on the web server.
		/// </summary>
		/// <param name="Resource">Resource, relative to the address of the server.</param>
		/// <returns>URL</returns>
		public static Uri CreateUrl(string Resource)
		{
			return new Uri("http://" + BrowserAddress + ":" + port.ToString() + Resource);
		}

		/// <summary>
		/// Waits for something to happen.
		/// </summary>
		/// <param name="Condition">Checks if it has happened.</param>
		public static async Task WaitUntil(Func<bool> Condition)
		{
			DateTime Latest = DateTime.UtcNow.Add(MaxWait);

			while (!Condition())
			{
				Assert.IsLessThan(Latest, DateTime.UtcNow, "Did not happen in time.");
				await Task.Delay(20);
			}
		}

		private static int GetFreePort()
		{
			using TcpListener Listener = new(IPAddress.Any, 0);

			Listener.Start();
			return ((IPEndPoint)Listener.LocalEndpoint).Port;
		}

		private sealed class Registration(Action Unregister) : IDisposable
		{
			public void Dispose() => Unregister();
		}
	}
}
