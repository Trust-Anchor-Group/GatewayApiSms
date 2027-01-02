using System.Net;
using Paiwise;
using Waher.IoTGateway;
using Waher.Security.JWT;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// Tests the page where the user enters the code in the SMS message, and the result of the login. Scripts on the page are not executed.
	/// </summary>
	[TestClass]
	[DoNotParallelize]
	public sealed class SmsLoginPageTests
	{
		[TestInitialize]
		public Task TestInitialize() => TestEnvironment.Reset();

		/// <summary>
		/// The user opens the link, and enters the code in the message. The link is returned to the service that requested the login, or is
		/// part of the message, if the response to the service is delayed until the login has ended.
		/// </summary>
		[TestMethod]
		[DataRow(false, DisplayName = "Login - Link returned")]
		[DataRow(true, DisplayName = "Login - Link in message")]
		public async Task Test_01_Login(bool Delayed)
		{
			TestLogin Login = await TestLogin.Start(Purpose: "To log in to the customer portal", Delayed: Delayed);

			// The page shows the purpose of the login, and where the code has been sent.

			LoginPage Page = await Login.OpenPage();

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.IsTrue(Page.HasForm);
			Assert.Contains(Login.Number, Page.Html);
			Assert.AreEqual("To log in to the customer portal", Page.Purpose);
			Assert.Contains("during 5 minutes", Page.Html);
			Assert.AreEqual(string.Empty, Page.Message);
			Assert.DoesNotContain(Login.Code, Page.Html.Replace(Login.Number, string.Empty));

			// Result shown to the user.

			CodeResult Result = await Login.EnterCode(Login.Code);

			Assert.IsTrue(Result.Ok);
			Assert.IsTrue(Result.Ended);
			Assert.Contains("You are logged in", Result.Message);

			// Result received by the Remote Login API. The user is identified by the phone number, and has no roles or privileges.

			RemoteAuthenticationEventArgs e = await Login.GetResult();

			Assert.IsTrue(e.Ok);
			Assert.AreSequenceEqual(new KeyValuePair<string, object>[]
			{
				new(JwtClaims.Subject, "tel:" + Login.Number),
				new(JwtClaims.PhoneNumber, Login.Number),
				new(JwtClaims.PhoneNumberVerified, true)
			}, e.JwtClaims);

			// Codes can only be used once.

			Result = await Login.EnterCode(Login.GetIncorrectCode(1));
			Assert.IsTrue(Result.Ended);

			Page = await Login.OpenPage();

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.IsFalse(Page.HasForm);
			Assert.Contains("You are logged in", Page.Message);
			Assert.AreEqual(1, Login.NrResults);
		}

		/// <summary>
		/// The login fails after three incorrect codes.
		/// </summary>
		[TestMethod]
		public async Task Test_02_IncorrectCodes()
		{
			TestLogin Login = await TestLogin.Start();

			foreach (string NotACode in new string[] { "", "12345", "1234567", "12345a", "+12345", "123.456" })
			{
				CodeResult NotCounted = await Login.EnterCode(NotACode);

				Assert.IsFalse(NotCounted.Ended, NotACode);
				Assert.Contains("Enter the six digits", NotCounted.Message);
			}

			CodeResult Result = await Login.EnterCode(Login.GetIncorrectCode(1));

			Assert.IsFalse(Result.Ok);
			Assert.IsFalse(Result.Ended);
			Assert.Contains("2 more times", Result.Message);

			Result = await Login.EnterCode(Login.GetIncorrectCode(2));

			Assert.IsFalse(Result.Ok);
			Assert.IsFalse(Result.Ended);
			Assert.Contains("once more", Result.Message);
			Assert.AreEqual(0, Login.NrResults);

			Result = await Login.EnterCode(Login.GetIncorrectCode(3));

			Assert.IsFalse(Result.Ok);
			Assert.IsTrue(Result.Ended);
			Assert.Contains("Too many incorrect codes", Result.Message);

			// The Remote Login API is told to count a failed login attempt.

			RemoteAuthenticationEventArgs e = await Login.GetResult();

			Assert.IsFalse(e.Ok);
			Assert.IsTrue(e.LogAuditFailure);
			Assert.Contains("Too many incorrect codes", e.ErrorMessage);

			// It is too late to enter the correct code.

			Result = await Login.EnterCode(Login.Code);

			Assert.IsFalse(Result.Ok);
			Assert.IsTrue(Result.Ended);

			LoginPage Page = await Login.OpenPage();

			Assert.AreEqual(HttpStatusCode.NotFound, Page.StatusCode);
			Assert.IsFalse(Page.HasForm);
			Assert.Contains("Too many incorrect codes", Page.Message);
			Assert.AreEqual(1, Login.NrResults);
		}

		/// <summary>
		/// The code is not entered in time.
		/// </summary>
		[TestMethod]
		[DataRow(false, DisplayName = "Timeout - Link returned")]
		[DataRow(true, DisplayName = "Timeout - Link in message")]
		public async Task Test_03_Timeout(bool Delayed)
		{
			TestLogin Login = await TestLogin.Start(Delayed: Delayed);

			Assert.IsTrue((await Login.OpenPage()).HasForm);

			// The link and the code are refused when the time is up, also if the login has not been removed yet.

			Login.Expire();
			await AssertNotValid(Login.Link, Login.Code);

			// The service that requested the login is informed when the login is removed. This is not counted as a failed login attempt.

			Login.Remove();

			RemoteAuthenticationEventArgs e = await Login.GetResult();

			Assert.IsFalse(e.Ok);
			Assert.IsFalse(e.LogAuditFailure);
			Assert.Contains("not entered in time", e.ErrorMessage);

			await AssertNotValid(Login.Link, Login.Code);
			Assert.AreEqual(1, Login.NrResults);
		}

		/// <summary>
		/// A code can only be used for the login it was created for, on the page of that login.
		/// </summary>
		[TestMethod]
		public async Task Test_04_OtherLogins()
		{
			TestLogin Login = await TestLogin.Start();
			TestLogin SameNumber = await StartWithOtherCode(Login, Login.Number);
			TestLogin OtherNumber = await StartWithOtherCode(Login, null);

			foreach (TestLogin Other in new TestLogin[] { SameNumber, OtherNumber })
			{
				Assert.IsFalse((await Other.EnterCode(Login.Code)).Ok);
				Assert.IsTrue((await Other.EnterCode(Other.Code)).Ok);
			}

			Assert.AreEqual(0, Login.NrResults);
			Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
		}

		/// <summary>
		/// Links that have been changed are not valid.
		/// </summary>
		[TestMethod]
		public async Task Test_05_InvalidLinks()
		{
			TestLogin Login = await TestLogin.Start();
			TestLogin Other = await TestLogin.Start();
			string Name = "/RemoteLogin/SMS";
			string Number = Login.Number;
			string Id = Login.Id;

			foreach (string Link in new string[]
			{
				Name, Name + "/", Name + "?Id=" + Id, Name + "/?Id=" + Id, Name + "/%zz?Id=" + Id, Name + "/{40+2}?Id={40+2}",
				Name + "/" + Number, Name + "/" + Number + "?Id=", Name + "/" + Number + "?Id=" + Id[1..], Name + "/" + Number + "?Id=x" + Id,
				Name + "/" + Number + "?Id=" + Other.Id, Name + "/" + Number + "?Id=" + Login.PetitionId,
				Name + "/" + Other.Number + "?Id=" + Id, Name + "/" + Number[1..] + "?Id=" + Id, Name + "/" + Number + "/?Id=" + Id
			})
			{
				await AssertNotValid(Link, Login.Code);
			}

			Assert.AreEqual(0, Login.NrResults);

			// Some programs encode the plus sign when the link is opened.

			string Encoded = Login.Link.Replace("+", "%2B");

			Assert.IsTrue((await TestLogin.OpenPage(Encoded)).HasForm);
			Assert.IsTrue((await TestLogin.EnterCode(Encoded, Login.Code)).Ok);
		}

		/// <summary>
		/// Codes can be pasted, and be entered using other keyboards.
		/// </summary>
		[TestMethod]
		[DataRow("{0}{1}{2}{3}{4}{5}", '0', DisplayName = "Digits - As it is")]
		[DataRow(" {0}{1}{2} {3}{4}{5}\n", '0', DisplayName = "Digits - White space")]
		[DataRow("{0}{1}{2}{3}{4}{5}", '\u0660', DisplayName = "Digits - Arabic digits")]
		public async Task Test_06_Digits(string Format, char Zero)
		{
			TestLogin Login = await TestLogin.Start();
			object[] Digits = [.. Login.Code.Select((ch) => (object)(char)(ch - '0' + Zero))];

			Assert.IsTrue((await Login.EnterCode(string.Format(Format, Digits))).Ok);
		}

		/// <summary>
		/// The purpose is provided by the service that requests the login. It is shown as it is, and cannot change the page.
		/// </summary>
		[TestMethod]
		[DataRow("{40+2} `{40+2}` {{40+2}}", DisplayName = "Purpose - Script")]
		[DataRow("]];40+2;[[ ((40+2)) ]]((40+2))[[", DisplayName = "Purpose - Script, implicit print")]
		[DataRow("\\{40+2\\} \\\\{40+2}", DisplayName = "Purpose - Script, escape characters")]
		[DataRow("<script>alert(1)</script> <img src=x onerror=alert(1)>", DisplayName = "Purpose - HTML, script")]
		[DataRow("</p></blockquote></form><form action=/x>", DisplayName = "Purpose - HTML, form")]
		[DataRow("&lt;b&gt; &amp; \"quotes\" & 'apostrophes'", DisplayName = "Purpose - HTML, entities")]
		[DataRow("[x](javascript:alert(1)) ![x](http://example.com/x.png) http://example.com/", DisplayName = "Purpose - Markdown, links")]
		[DataRow("# Heading **bold** _it_ ~x~ ^y^ | a | b | :smile: (c) 1/2 [%Details] [~x]", DisplayName = "Purpose - Markdown, formats")]
		[DataRow("x\r\n\r\n# Heading\r\n\r\n{{40+2}}\r\n\r\n```\r\n{40+2}\r\n```", DisplayName = "Purpose - Markdown, blocks")]
		public async Task Test_07_Purpose(string Purpose)
		{
			TestLogin Login = await TestLogin.Start(Purpose: Purpose);
			LoginPage Page = await Login.OpenPage();
			string Expected = string.Join(' ', Purpose.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.AreEqual(Expected, Page.Purpose);
			Assert.IsTrue(Page.HasForm);
			Assert.HasCount(2, Page.Html.Split("<form"));
			Assert.Contains("Purpose: " + Expected[..Math.Min(Expected.Length, 119)], Login.Message.Text);
			Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
		}

		/// <summary>
		/// The form can be used without the script on the page.
		/// </summary>
		[TestMethod]
		public async Task Test_08_Form()
		{
			TestLogin Login = await TestLogin.Start();
			LoginPage Page = await Login.PostForm("<b>{40+2}</b>");

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.IsTrue(Page.HasForm);
			Assert.Contains("Enter the six digits", Page.Message);
			Assert.DoesNotContain("42</b>", Page.Html);

			Page = await Login.PostForm(Login.GetIncorrectCode(1));

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.IsTrue(Page.HasForm);
			Assert.Contains("2 more times", Page.Message);

			Page = await Login.PostForm(Login.Code);

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.IsFalse(Page.HasForm);
			Assert.Contains("You are logged in", Page.Message);
			Assert.IsTrue((await Login.GetResult()).Ok);
		}

		/// <summary>
		/// Requests without a code are refused, and do not affect the login.
		/// </summary>
		[TestMethod]
		[DataRow("")]
		[DataRow("{}")]
		[DataRow("[]")]
		[DataRow("{\"Code\"")]
		[DataRow("{\"Code\":null}")]
		[DataRow("{\"Code\":123456}")]
		[DataRow("{\"Code\":{\"Code\":\"123456\"}}")]
		public async Task Test_09_InvalidRequests(string Json)
		{
			TestLogin Login = await TestLogin.Start();

			using (HttpResponseMessage Response = await TestLogin.Post(Login.Link, Json))
			{
				Assert.AreEqual(HttpStatusCode.BadRequest, Response.StatusCode);
			}

			Assert.Contains("2 more times", (await Login.EnterCode(Login.GetIncorrectCode(1))).Message);
			Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
		}

		/// <summary>
		/// The number of attempts cannot be exceeded by entering several codes at the same time.
		/// </summary>
		[TestMethod]
		public async Task Test_10_SimultaneousCodes()
		{
			TestLogin Login = await TestLogin.Start();
			CodeResult[] Results = await Task.WhenAll(Enumerable.Range(1, 20).Select((i) => Login.EnterCode(Login.GetIncorrectCode(i))));

			Assert.AreEqual(2, Results.Count((Result) => !Result.Ended));
			Assert.DoesNotContain((Result) => Result.Ok, Results);
			Assert.IsFalse((await Login.GetResult()).Ok);

			Login = await TestLogin.Start();
			Results = await Task.WhenAll(Enumerable.Range(1, 20).Select((_) => Login.EnterCode(Login.Code)));

			Assert.IsTrue(Results.All((Result) => Result.Ok));
			Assert.IsTrue((await Login.GetResult()).Ok);
		}

		/// <summary>
		/// Browsers are blocked after repeated failures. The Remote Login API counts failures for the remote endpoint provided by the service that
		/// requested the login. The endpoint of the browser is counted here, if it is not the same.
		/// </summary>
		[TestMethod]
		[DataRow(TestLogin.DefaultRemoteEndPoint, true)]
		[DataRow(TestEnvironment.BrowserAddress + ":12345", false)]
		public async Task Test_11_BlockedBrowsers(string RemoteEndPoint, bool Counted)
		{
			TestLogin Login = await TestLogin.Start();

			for (int i = 0; i < 5; i++)
			{
				TestLogin Failed = await TestLogin.Start(RemoteEndPoint: RemoteEndPoint);
				await Failed.EnterTooManyIncorrectCodes();

				Assert.HasCount(Counted ? 1 : 0, TestEnvironment.Events.GetEvents("LoginFailure", Failed.Number));
			}

			await TestEnvironment.WaitForLoginAuditor();

			if (Counted)
			{
				Assert.AreEqual(HttpStatusCode.TooManyRequests, (await Login.OpenPage()).StatusCode);

				using HttpResponseMessage Response = await TestLogin.Post(Login.Link, "{\"Code\":\"" + Login.Code + "\"}");

				Assert.AreEqual(HttpStatusCode.TooManyRequests, Response.StatusCode);
				Assert.AreEqual(0, Login.NrResults);
			}
			else
				Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
		}

		/// <summary>
		/// Open pages are informed when the login ends. Each page is only informed about its own login.
		/// </summary>
		[TestMethod]
		public async Task Test_12_Events()
		{
			TestLogin Successful = await TestLogin.Start();
			TestLogin Rejected = await TestLogin.Start(Successful.Number);
			TestLogin TimedOut = await TestLogin.Start(Successful.Number);

			using TestTab SuccessfulTab = await TestTab.Open(Successful.Link);
			using TestTab RejectedTab = await TestTab.Open(Rejected.Link);
			using TestTab TimedOutTab = await TestTab.Open(TimedOut.Link);

			TimedOut.Remove();
			await TimedOut.GetResult();
			await Rejected.EnterTooManyIncorrectCodes();
			CodeResult Result = await Successful.EnterCode(Successful.Code);

			Assert.AreEqual(Result, await SuccessfulTab.GetResult());

			Result = await RejectedTab.GetResult();

			Assert.IsFalse(Result.Ok);
			Assert.IsTrue(Result.Ended);
			Assert.Contains("Too many incorrect codes", Result.Message);

			Result = await TimedOutTab.GetResult();

			Assert.IsFalse(Result.Ok);
			Assert.IsTrue(Result.Ended);
			Assert.Contains("not entered in time", Result.Message);
		}

		/// <summary>
		/// The user does not have to wait for the service that requested the login.
		/// </summary>
		[TestMethod]
		public async Task Test_13_SlowService()
		{
			TaskCompletionSource Processed = new(TaskCreationOptions.RunContinuationsAsynchronously);
			TestLogin Login = await TestLogin.Start(ResultProcessed: Processed.Task);

			try
			{
				Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
				Assert.IsTrue((await Login.GetResult()).Ok);
			}
			finally
			{
				Processed.SetResult();
			}
		}

		/// <summary>
		/// The page is not stored by browsers, cannot be shown inside other pages, and does not send the link to other servers.
		/// </summary>
		[TestMethod]
		public async Task Test_14_Headers()
		{
			TestLogin Login = await TestLogin.Start();
			LoginPage Page = await Login.OpenPage();

			Assert.Contains("no-store", GetHeader(Page, "Cache-Control"));
			Assert.AreEqual("DENY", GetHeader(Page, "X-Frame-Options"));
			Assert.AreEqual("same-origin", GetHeader(Page, "Referrer-Policy"));
			Assert.Contains("frame-ancestors 'none'", GetHeader(Page, "Content-Security-Policy"));
			Assert.Contains("form-action 'self'", GetHeader(Page, "Content-Security-Policy"));
			Assert.IsFalse(Page.Headers.Contains("Set-Cookie"));
		}

		/// <summary>
		/// The file with the page only shows something if a link is opened. Its script can be downloaded.
		/// </summary>
		[TestMethod]
		public async Task Test_15_Files()
		{
			LoginPage Page = await TestLogin.OpenPage("/GatewayAPI/SmsLogin.md");

			Assert.AreEqual(HttpStatusCode.NotFound, Page.StatusCode);
			Assert.IsFalse(Page.HasForm);

			Page = await (await TestLogin.Start()).OpenPage();

			Assert.Contains("src=\"/Events.js\"", Page.Html);
			Assert.Contains("src=\"/GatewayAPI/SmsLogin.js\"", Page.Html);

			Page = await TestLogin.OpenPage("/GatewayAPI/SmsLogin.js");

			Assert.AreEqual(HttpStatusCode.OK, Page.StatusCode);
			Assert.Contains("function SmsLoginEnded(Data)", Page.Html);		// Name of the event sent to open pages.
		}

		private static string GetHeader(LoginPage Page, string Name)
		{
			return string.Join(", ", Page.Headers.GetValues(Name));
		}

		private static async Task<TestLogin> StartWithOtherCode(TestLogin Login, string? Number)
		{
			TestLogin Result;

			do
			{
				Result = await TestLogin.Start(Number);
			}
			while (Result.Code == Login.Code);

			return Result;
		}

		private static async Task AssertNotValid(string Link, string Code)
		{
			LoginPage Page = await TestLogin.OpenPage(Link);

			Assert.AreEqual(HttpStatusCode.NotFound, Page.StatusCode, Link);
			Assert.IsFalse(Page.HasForm, Link);
			Assert.Contains("The link is not valid", Page.Message);

			CodeResult Result = await TestLogin.EnterCode(Link, Code);

			Assert.IsFalse(Result.Ok, Link);
			Assert.IsTrue(Result.Ended, Link);
			Assert.Contains("The link is not valid", Result.Message);
		}
	}
}
