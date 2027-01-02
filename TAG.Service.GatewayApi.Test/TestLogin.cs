using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Paiwise;
using Waher.Content;
using Waher.Runtime.Inventory;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// Page shown to the user.
	/// </summary>
	/// <param name="StatusCode">Status of the response.</param>
	/// <param name="Headers">Headers of the response.</param>
	/// <param name="Html">HTML</param>
	internal sealed record LoginPage(HttpStatusCode StatusCode, HttpResponseHeaders Headers, string Html)
	{
		/// <summary>
		/// If a code can be entered on the page.
		/// </summary>
		public bool HasForm => this.Html.Contains("<form id=\"SmsLoginForm\" method=\"post\">") && this.Html.Contains("name=\"Code\"");

		/// <summary>
		/// Message shown to the user.
		/// </summary>
		public string Message => this.GetText("<p id=\"SmsLoginMessage\"[^>]*>(.*?)</p>");

		/// <summary>
		/// Purpose of the login, as shown to the user.
		/// </summary>
		public string Purpose => this.GetText("<blockquote>\\s*<p>(.*?)</p>\\s*</blockquote>");

		private string GetText(string Pattern)
		{
			Match Match = Regex.Match(this.Html, Pattern, RegexOptions.Singleline);

			Assert.IsTrue(Match.Success, this.Html);
			Assert.DoesNotContain("<", Match.Groups[1].Value);	// Only text. Nothing is formatted, and there are no links.

			return WebUtility.HtmlDecode(Match.Groups[1].Value);
		}
	}

	/// <summary>
	/// Response to a code sent by the script on the page.
	/// </summary>
	/// <param name="Ok">If the user has been logged in.</param>
	/// <param name="Ended">If the login has ended, and no more codes can be entered.</param>
	/// <param name="Message">Message shown to the user.</param>
	internal sealed record CodeResult(bool Ok, bool Ended, string Message);

	/// <summary>
	/// Login using a phone number. Takes the place of the Remote Login API, and of the user.
	/// </summary>
	internal sealed class TestLogin
	{
		/// <summary>
		/// Purpose of logins.
		/// </summary>
		public const string DefaultPurpose = "To log in to the customer portal";

		/// <summary>
		/// Remote endpoint provided by the service that requests a login. The address is reserved for documentation (RFC 5737).
		/// </summary>
		public const string DefaultRemoteEndPoint = "192.0.2.1:12345";

		private static readonly HttpClient browser = TestEnvironment.CreateBrowser();
		private static int lastNumber = 0;

		private readonly TaskCompletionSource<RemoteAuthenticationEventArgs> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly IRemoteAuthentication authentication;
		private readonly Task resultProcessed;
		private int nrResults = 0;

		private TestLogin(string Number, IRemoteAuthentication Authentication, Task ResultProcessed)
		{
			this.Number = Number;
			this.authentication = Authentication;
			this.resultProcessed = ResultProcessed;
		}

		/// <summary>
		/// Phone number
		/// </summary>
		public string Number { get; }

		/// <summary>
		/// Magic Link returned to the service that requested the login, or sent to the user. It is relative to the address of the server.
		/// </summary>
		public string Link { get; private set; } = string.Empty;

		/// <summary>
		/// Identifier of the login, returned to the Remote Login API.
		/// </summary>
		public string PetitionId { get; private set; } = string.Empty;

		/// <summary>
		/// Message received by the user.
		/// </summary>
		public SmsMessage Message { get; private set; } = new(string.Empty, string.Empty, [], string.Empty);

		/// <summary>
		/// Code in the message.
		/// </summary>
		public string Code => this.Message.Code;

		/// <summary>
		/// Identifier in the link.
		/// </summary>
		public string Id => this.Link[(this.Link.IndexOf("?Id=") + 4)..];

		/// <summary>
		/// Number of times the Remote Login API has been informed about the result.
		/// </summary>
		public int NrResults => this.nrResults;

		/// <summary>
		/// Creates a new phone number. It begins as the mobile phone numbers reserved for use in fiction in the United Kingdom, but is longer
		/// than phone numbers there, so nobody can have it.
		/// </summary>
		/// <returns>Phone number, in international number format.</returns>
		public static string CreateNumber()
		{
			return "+447700900" + (Interlocked.Increment(ref lastNumber) % 100000).ToString("D5");
		}

		/// <summary>
		/// Creates a remote authentication, as the Remote Login API does.
		/// </summary>
		/// <param name="Number">Phone number</param>
		/// <returns>Remote authentication</returns>
		public static async Task<IRemoteAuthentication> CreateAuthentication(string Number)
		{
			RemoteIdentifier Identifier = new("SMS", Number);
			IRemoteAuthenticator Authenticator = Types.FindBest<IRemoteAuthenticator, IRemoteIdentifier>(Identifier);

			return await Authenticator.CreateAuthentication(Identifier);
		}

		/// <summary>
		/// Starts a login, as the Remote Login API does.
		/// </summary>
		/// <param name="Number">Phone number. If null, a new phone number is used.</param>
		/// <param name="Purpose">Purpose of the login.</param>
		/// <param name="RemoteEndPoint">Remote endpoint provided by the service that requests the login.</param>
		/// <param name="ResultProcessed">When the result of the login has been processed. If null, it is processed at once.</param>
		/// <param name="Delayed">If the response to the service is delayed until the login has ended. It cannot contain the link then.</param>
		/// <returns>Login</returns>
		public static async Task<TestLogin> Start(string? Number = null, string Purpose = DefaultPurpose,
			string RemoteEndPoint = DefaultRemoteEndPoint, Task? ResultProcessed = null, bool Delayed = false)
		{
			Number ??= CreateNumber();

			IRemoteAuthentication Authentication = await CreateAuthentication(Number);
			TestLogin Login = new(Number, Authentication, ResultProcessed ?? Task.CompletedTask);

			Assert.IsTrue(await Authentication.IsValidAddress());
			Assert.IsTrue(await Authentication.IsLegalIdAvailable());
			Assert.IsTrue(await Authentication.IsPermitted(new TestUser()));

			if (!Delayed)
				Login.Link = await Login.GetLink(Purpose, RemoteEndPoint);

			Login.PetitionId = await Authentication.Start(Purpose, RemoteEndPoint, Login.ResultReceived, Login);
			Login.Message = FakeGatewayApi.GetMessages(Number).Last();

			if (Delayed)
			{
				// The Remote Login API refuses the request if the login needs a link that cannot be returned.

				Assert.IsNull(await Authentication.GetChallengeUri(Purpose, RemoteEndPoint));
				Login.Link = Login.Message.Link!.PathAndQuery;
			}

			return Login;
		}

		/// <summary>
		/// Gets the link, relative to the address of the server.
		/// </summary>
		/// <param name="Purpose">Purpose of the login.</param>
		/// <param name="RemoteEndPoint">Remote endpoint provided by the service that requests the login.</param>
		/// <returns>Link</returns>
		public async Task<string> GetLink(string Purpose = DefaultPurpose, string RemoteEndPoint = DefaultRemoteEndPoint)
		{
			return (await this.authentication.GetChallengeUri(Purpose, RemoteEndPoint)).PathAndQuery;
		}

		private Task ResultReceived(object Sender, RemoteAuthenticationEventArgs e)
		{
			Interlocked.Increment(ref this.nrResults);
			this.result.TrySetResult(e);

			return this.resultProcessed;
		}

		/// <summary>
		/// Waits for the result of the login.
		/// </summary>
		/// <returns>Result, as received by the Remote Login API.</returns>
		public async Task<RemoteAuthenticationEventArgs> GetResult()
		{
			RemoteAuthenticationEventArgs e = await this.result.Task.WaitAsync(TestEnvironment.MaxWait);

			Assert.AreSame(this, e.State);
			Assert.AreEqual(1, this.nrResults);

			return e;
		}

		/// <summary>
		/// Gets a code that is not correct.
		/// </summary>
		/// <param name="Index">Different numbers give different codes.</param>
		/// <returns>Incorrect code</returns>
		public string GetIncorrectCode(int Index)
		{
			return ((int.Parse(this.Code) + Index) % 1000000).ToString("D6");
		}

		/// <summary>
		/// Opens the page in a browser.
		/// </summary>
		/// <returns>Page</returns>
		public Task<LoginPage> OpenPage()
		{
			return OpenPage(this.Link);
		}

		/// <summary>
		/// Opens a page in a browser.
		/// </summary>
		/// <param name="Link">Link to the page.</param>
		/// <returns>Page</returns>
		public static async Task<LoginPage> OpenPage(string Link)
		{
			using HttpResponseMessage Response = await browser.GetAsync(Link);
			return await GetPage(Response);
		}

		/// <summary>
		/// Enters a code in a browser that does not execute scripts.
		/// </summary>
		/// <param name="Code">Code entered by the user.</param>
		/// <returns>Page</returns>
		public async Task<LoginPage> PostForm(string Code)
		{
			using FormUrlEncodedContent Form = new([new KeyValuePair<string, string>("Code", Code)]);
			using HttpResponseMessage Response = await browser.PostAsync(this.Link, Form);

			return await GetPage(Response);
		}

		private static async Task<LoginPage> GetPage(HttpResponseMessage Response)
		{
			return new LoginPage(Response.StatusCode, Response.Headers, await Response.Content.ReadAsStringAsync());
		}

		/// <summary>
		/// Enters a code on the page.
		/// </summary>
		/// <param name="Code">Code entered by the user.</param>
		/// <returns>Response to the script on the page.</returns>
		public Task<CodeResult> EnterCode(string Code)
		{
			return EnterCode(this.Link, Code);
		}

		/// <summary>
		/// Enters a code on a page.
		/// </summary>
		/// <param name="Link">Link to the page.</param>
		/// <param name="Code">Code entered by the user.</param>
		/// <returns>Response to the script on the page.</returns>
		public static async Task<CodeResult> EnterCode(string Link, string Code)
		{
			using HttpResponseMessage Response = await Post(Link, JSON.Encode(new Dictionary<string, object>() { { "Code", Code } }, false));
			string Json = await Response.Content.ReadAsStringAsync();

			Assert.AreEqual(HttpStatusCode.OK, Response.StatusCode, Json);

			Dictionary<string, object> Result = (Dictionary<string, object>)JSON.Parse(Json);

			return new CodeResult((bool)Result["Ok"], (bool)Result["Ended"], (string)Result["Message"]);
		}

		/// <summary>
		/// Posts JSON to a page.
		/// </summary>
		/// <param name="Link">Link to the page.</param>
		/// <param name="Json">JSON</param>
		/// <returns>Response</returns>
		public static async Task<HttpResponseMessage> Post(string Link, string Json)
		{
			using StringContent Content = new(Json, Encoding.UTF8, "application/json");
			return await browser.PostAsync(Link, Content);
		}

		/// <summary>
		/// Enters incorrect codes until the login fails.
		/// </summary>
		public async Task EnterTooManyIncorrectCodes()
		{
			for (int i = 1; i <= 3; i++)
				await this.EnterCode(this.GetIncorrectCode(i));
		}

		/// <summary>
		/// Makes the time to enter the code run out.
		/// </summary>
		public void Expire()
		{
			this.authentication.GetType().GetField("expires", BindingFlags.Instance | BindingFlags.NonPublic)!.
				SetValue(this.authentication, DateTime.UtcNow);
		}

		/// <summary>
		/// Removes the login from the cache, as the cache does a few seconds after the time has run out.
		/// </summary>
		public void Remove()
		{
			object Logins = GetCache("logins");
			Logins.GetType().GetMethod("Remove", [typeof(string)])!.Invoke(Logins, [this.Id]);
		}

		/// <summary>
		/// Makes the codes sent to the phone number older.
		/// </summary>
		/// <param name="Age">Age to add.</param>
		public void AddAge(TimeSpan Age)
		{
			object Codes = GetCache("codesPerNumber");
			object?[] Arguments = [this.Number, null];

			Assert.IsTrue((bool)Codes.GetType().GetMethod("TryGetValue")!.Invoke(Codes, Arguments)!);

			LinkedList<DateTime> Sent = (LinkedList<DateTime>)Arguments[1]!;

			for (LinkedListNode<DateTime>? Node = Sent.First; Node is not null; Node = Node.Next)
				Node.Value = Node.Value.Subtract(Age);
		}

		private static object GetCache(string Name)
		{
			Type Type = typeof(SmsAuthenticator).Assembly.GetType("TAG.Service.GatewayApi.SmsRemoteAuthentication")!;
			return Type.GetField(Name, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
		}
	}
}
