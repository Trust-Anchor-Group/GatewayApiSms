using System.Text.RegularExpressions;
using Paiwise;
using Waher.Events;
using Waher.IoTGateway;
using Waher.Networking.HTTP;
using Waher.Runtime.Inventory;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// Tests <see cref="SmsAuthenticator"/>, as it is used by the Remote Login API: Phone numbers, messages, links and limits. What happens
	/// when the user opens the link is tested in <see cref="SmsLoginPageTests"/>.
	/// </summary>
	[TestClass]
	[DoNotParallelize]
	public sealed class SmsAuthenticatorTests
	{
		[TestInitialize]
		public Task TestInitialize() => TestEnvironment.Reset();

		/// <summary>
		/// The Remote Login API finds the authenticator, given the address type in the request.
		/// </summary>
		[TestMethod]
		[DataRow("SMS", true)]
		[DataRow("sms", true)]
		[DataRow("EMail", false)]
		[DataRow("", false)]
		public void Test_01_AddressType(string AddressType, bool Supported)
		{
			RemoteIdentifier Identifier = new(AddressType, "+447700900123");
			IRemoteAuthenticator? Authenticator = Types.FindBest<IRemoteAuthenticator, IRemoteIdentifier>(Identifier);

			Assert.AreEqual(Supported, Authenticator is SmsAuthenticator);
		}

		/// <summary>
		/// Numbers must have international number format, without separators.
		/// </summary>
		[TestMethod]
		[DataRow("+1234567", DisplayName = "Valid Number - Shortest number")]
		[DataRow("+123456789012345", DisplayName = "Valid Number - Longest number")]
		[DataRow("+447700900123", DisplayName = "Valid Number - Mobile phone number")]
		public async Task Test_02_ValidNumbers(string Number)
		{
			TestLogin Login = await TestLogin.Start(Number);

			Assert.AreSequenceEqual(new string[] { Number[1..] }, Login.Message.Recipients);
		}

		/// <summary>
		/// Nothing is sent to other numbers.
		/// </summary>
		[TestMethod]
		[DataRow("", DisplayName = "Invalid Number - Empty")]
		[DataRow("+", DisplayName = "Invalid Number - Only plus sign")]
		[DataRow("+123456", DisplayName = "Invalid Number - Too short")]
		[DataRow("+1234567890123456", DisplayName = "Invalid Number - Too long")]
		[DataRow("07700900123", DisplayName = "Invalid Number - National number")]
		[DataRow("447700900123", DisplayName = "Invalid Number - No plus sign")]
		[DataRow("00447700900123", DisplayName = "Invalid Number - Zeros instead of plus sign")]
		[DataRow("++447700900123", DisplayName = "Invalid Number - Two plus signs")]
		[DataRow("+0447700900123", DisplayName = "Invalid Number - Country code beginning with zero")]
		[DataRow("+44(0)7700900123", DisplayName = "Invalid Number - Parentheses")]
		[DataRow("+44 7700 900123", DisplayName = "Invalid Number - Spaces")]
		[DataRow("+44-7700-900123", DisplayName = "Invalid Number - Hyphens")]
		[DataRow(" +447700900123", DisplayName = "Invalid Number - Space first")]
		[DataRow("+447700900123\n", DisplayName = "Invalid Number - Line break last")]
		[DataRow("+44770090012a", DisplayName = "Invalid Number - Letter")]
		[DataRow("+\u0664\u0664\u0667\u0667\u0660\u0660\u0669\u0660\u0660\u0661\u0662\u0663", DisplayName = "Invalid Number - Arabic digits")]
		[DataRow("tel:+447700900123", DisplayName = "Invalid Number - URI")]
		[DataRow("+447700900123,+447700900124", DisplayName = "Invalid Number - Two numbers")]
		[DataRow("+447700900123/../x", DisplayName = "Invalid Number - Path")]
		[DataRow("+447700900123?Id=x", DisplayName = "Invalid Number - Query")]
		public async Task Test_03_InvalidNumbers(string Number)
		{
			IRemoteAuthentication Authentication = await TestLogin.CreateAuthentication(Number);

			Assert.IsFalse(await Authentication.IsValidAddress());
			Assert.IsFalse(await Authentication.IsPermitted(new TestUser()));

			await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Authentication.Start(TestLogin.DefaultPurpose,
				TestLogin.DefaultRemoteEndPoint, (Sender, e) => Task.CompletedTask, null));

			Assert.AreEqual(0, FakeGatewayApi.NrMessages);
		}

		/// <summary>
		/// The message contains the code, and explains its purpose. It is sent once.
		/// </summary>
		[TestMethod]
		public async Task Test_04_Message()
		{
			TestLogin Login = await TestLogin.Start(Purpose: "To log in to the customer portal");
			SmsMessage Message = Login.Message;

			Assert.AreEqual(1, FakeGatewayApi.NrMessages);
			Assert.AreSequenceEqual(new string[] { Login.Number[1..] }, Message.Recipients);

			// The only number with six digits is the code. Phones look for it, to suggest it to the user.

			Assert.HasCount(1, Regex.Matches(Message.Text, "[0-9]{6,}"));
			Assert.MatchesRegex("^[0-9]{6} ", Message.Text);
			Assert.Contains("code to log in", Message.Text);
			Assert.Contains("Purpose: To log in to the customer portal", Message.Text);
			Assert.Contains("within 5 minutes.", Message.Text);
			Assert.Contains("Never give it to anyone", Message.Text);

			// The service that requested the login opens the page.

			Assert.IsNull(Message.Link);

			// The code is only known by the one who reads the message.

			Assert.DoesNotContain(Login.Code, Login.Link.Replace(Login.Number, string.Empty));
			Assert.DoesNotContain(Login.Code, Login.PetitionId);
		}

		/// <summary>
		/// The purpose is provided by the service that requests the login. It occupies one row, and cannot look like something else.
		/// </summary>
		[TestMethod]
		[DataRow("First\r\nSecond", "First Second", DisplayName = "Purpose on One Row - Line break")]
		[DataRow("  First\n\n\n\t Second  ", "First Second", DisplayName = "Purpose on One Row - White space")]
		[DataRow("First\u2028Second\u2029Third\u0085Fourth", "First Second Third Fourth", DisplayName = "Purpose on One Row - Other line breaks")]
		[DataRow("First\0\u0007\u001bSecond", "First Second", DisplayName = "Purpose on One Row - Control characters")]
		public async Task Test_05_PurposeOnOneRow(string Purpose, string Expected)
		{
			TestLogin Login = await TestLogin.Start(Purpose: Purpose);
			string[] Rows = Login.Message.Text.Split('\n');

			Assert.HasCount(2, Rows);
			Assert.EndsWith("Purpose: " + Expected, Rows[0]);
			Assert.DoesNotContain((ch) => char.IsControl(ch) && ch != '\n', Login.Message.Text);
			Assert.AreEqual(Expected, (await Login.OpenPage()).Purpose);
		}

		/// <summary>
		/// Long messages are divided into parts that cost money. Long purposes are shortened, without dividing characters.
		/// </summary>
		[TestMethod]
		[DataRow("x", 200, DisplayName = "Long Purpose - Letters")]
		[DataRow("\U0001F600", 100, DisplayName = "Long Purpose - Emojis")]
		[DataRow("x\U0001F600", 100, DisplayName = "Long Purpose - Letters and emojis")]
		public async Task Test_06_LongPurpose(string Text, int Count)
		{
			string Purpose = string.Concat(Enumerable.Repeat(Text, Count));
			TestLogin Login = await TestLogin.Start(Purpose: Purpose);
			string Shortened = Regex.Match(Login.Message.Text, "Purpose: (.*)\u2026\n").Groups[1].Value;

			Assert.IsInRange(117, 119, Shortened.Length);
			Assert.StartsWith(Shortened, Purpose);
			Assert.IsFalse(char.IsHighSurrogate(Shortened[^1]));
			Assert.AreEqual(Purpose, (await Login.OpenPage()).Purpose);		// The page has space for it.
		}

		/// <summary>
		/// Codes are random, and always have six digits.
		/// </summary>
		[TestMethod]
		public async Task Test_07_RandomCodes()
		{
			HashSet<string> Codes = [];
			int i;

			for (i = 0; i < 300; i++)
			{
				TestLogin Login = await TestLogin.Start();

				Assert.MatchesRegex("^[0-9]{6} ", Login.Message.Text);
				Codes.Add(Login.Code);
			}

			// On average, one code in 22 such tests is the same as an earlier one, and 30 codes in each test begin with the same digit.

			Assert.IsGreaterThan(290, Codes.Count);

			for (i = 0; i < 10; i++)
				Assert.Contains((Code) => Code[0] == '0' + i, Codes, "No code begins with " + i.ToString());
		}

		/// <summary>
		/// The link contains the phone number, and an identifier only known by the service that requested the login. The link does not change
		/// when the service asks for the result.
		/// </summary>
		[TestMethod]
		public async Task Test_08_Link()
		{
			TestLogin Login = await TestLogin.Start();
			TestLogin Login2 = await TestLogin.Start(Login.Number);

			Assert.MatchesRegex("^/RemoteLogin/SMS/\\" + Login.Number + "\\?Id=[A-Za-z0-9_-]{22}$", Login.Link);
			Assert.AreEqual(Login.Link, await Login.GetLink());

			Assert.AreNotEqual(Login.Id, Login2.Id);
			Assert.AreNotEqual(Login.PetitionId, Login2.PetitionId);
			Assert.AreNotEqual(Login.Id, Login.PetitionId);
			Assert.IsGreaterThanOrEqualTo(43, Login.PetitionId.Length);		// 256 bits
		}

		/// <summary>
		/// The service that requests the login receives the link to the page, and could request new codes and guess. Therefore, only five codes
		/// are sent to the same phone number in an hour.
		/// </summary>
		[TestMethod]
		public async Task Test_09_LimitPerNumber()
		{
			string Number = TestLogin.CreateNumber();
			TestLogin? Login = null;
			int i;

			for (i = 0; i < 5; i++)
				Login = await TestLogin.Start(Number);

			await AssertRefused(Number);
			await TestLogin.Start();	// Other phone numbers are not affected.

			Assert.HasCount(5, FakeGatewayApi.GetMessages(Number));

			// The codes are forgotten after an hour.

			Login!.AddAge(TimeSpan.FromMinutes(58));
			await AssertRefused(Number);

			Login.AddAge(TimeSpan.FromMinutes(2));

			for (i = 0; i < 5; i++)
				Login = await TestLogin.Start(Number);

			await AssertRefused(Number);

			// Somebody who can read the messages does not need to guess. New codes can be sent after a successful login.

			Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);

			for (i = 0; i < 5; i++)
				await TestLogin.Start(Number);

			await AssertRefused(Number);
		}

		/// <summary>
		/// The limit cannot be avoided by requesting several logins at the same time.
		/// </summary>
		[TestMethod]
		public async Task Test_10_SimultaneousRequests()
		{
			string Number = TestLogin.CreateNumber();
			int NrRefused = 0;

			await Task.WhenAll(Enumerable.Range(0, 20).Select((_) => Task.Run(async () =>
			{
				try
				{
					await TestLogin.Start(Number);
				}
				catch (ServiceUnavailableException)
				{
					Interlocked.Increment(ref NrRefused);
				}
			})));

			Assert.AreEqual(15, NrRefused);
			Assert.HasCount(5, FakeGatewayApi.GetMessages(Number));
		}

		/// <summary>
		/// If the message cannot be sent, the login cannot start. The reason is logged for the operator of the Neuron(R), but not returned to
		/// the service. Such messages are not counted.
		/// </summary>
		[TestMethod]
		[DataRow(true, "Number not in service.")]
		[DataRow(false, "GatewayAPI not properly configured.")]
		public async Task Test_11_NotSent(bool Configured, string Reason)
		{
			string Number = TestLogin.CreateNumber();
			int NrResults = 0;

			if (Configured)
				FakeGatewayApi.RefuseMessages(Reason);
			else
				await TestEnvironment.Configure(ApiKey: string.Empty);

			for (int i = 0; i < 6; i++)
			{
				ServiceUnavailableException ex = await AssertRefused(Number, i % 2 == 1);
				Assert.DoesNotContain(Reason, (string)await ex.GetContentObjectAsync());
			}

			// The service is informed once. Nobody can use the link.

			IRemoteAuthentication Authentication = await TestLogin.CreateAuthentication(Number);
			Uri Link = await Authentication.GetChallengeUri(TestLogin.DefaultPurpose, TestLogin.DefaultRemoteEndPoint);

			await Assert.ThrowsExactlyAsync<ServiceUnavailableException>(() => Authentication.Start(TestLogin.DefaultPurpose,
				TestLogin.DefaultRemoteEndPoint, (Sender, e) =>
				{
					NrResults++;
					return Task.CompletedTask;
				}, null));

			Assert.AreEqual(0, NrResults);
			Assert.IsFalse((await TestLogin.OpenPage(Link.PathAndQuery)).HasForm);

			Event[] Events = TestEnvironment.Events.GetEvents("SmsLoginFailed", Number);

			Assert.HasCount(7, Events);

			foreach (Event Event in Events)
			{
				Assert.AreEqual(EventType.Error, Event.Type);
				Assert.Contains(Reason, Event.Message);
			}

			await TestEnvironment.Reset();
			await TestLogin.Start(Number);
		}

		/// <summary>
		/// Messages are sent as configured.
		/// </summary>
		[TestMethod]
		[DataRow("", false, "Neuron", "gatewayapi.com")]
		[DataRow("MyCompany", true, "MyCompany", "gatewayapi.eu")]
		public async Task Test_12_Configuration(string LoginSender, bool Europe, string ExpectedSender, string ExpectedServer)
		{
			await TestEnvironment.Configure(LoginSender: LoginSender, Europe: Europe);

			TestLogin Login = await TestLogin.Start();

			Assert.AreEqual(ExpectedSender, Login.Message.Sender);
			Assert.AreEqual(ExpectedServer, Login.Message.Server);
		}

		/// <summary>
		/// If the response to the service is delayed until the login has ended, the service cannot open the page. The user receives the link
		/// instead, in the same message as the code.
		/// </summary>
		[TestMethod]
		public async Task Test_13_LinkInMessage()
		{
			TestLogin Login = await TestLogin.Start(Purpose: "To log in to the customer portal", Delayed: true);
			string[] Rows = Login.Message.Text.Split('\n');

			Assert.AreEqual(1, FakeGatewayApi.NrMessages);
			Assert.AreSequenceEqual(new string[] { Login.Number[1..] }, Login.Message.Recipients);

			// The link has a row of its own. Phones only recognize all of it, if nothing follows it.

			Assert.HasCount(4, Rows);
			Assert.AreEqual(Login.Code + " is your code to log in. Purpose: To log in to the customer portal", Rows[0]);
			Assert.AreEqual("Enter it within 5 minutes here:", Rows[1]);
			Assert.AreEqual(Gateway.GetUrl(Login.Link), Rows[2]);
			Assert.AreEqual("Never give it to anyone. If you are not logging in, ignore this message.", Rows[3]);

			Assert.MatchesRegex("^/RemoteLogin/SMS/\\" + Login.Number + "\\?Id=[A-Za-z0-9_-]{21}[AQgw]$", Login.Link);

			// Neither the link, nor the identifier returned to the Remote Login API, is enough to log in.

			Assert.DoesNotContain(Login.Code, Login.Link.Replace(Login.Number, string.Empty));
			Assert.DoesNotContain(Login.PetitionId, Login.Message.Text);
			Assert.DoesNotContain(Login.Id, Login.PetitionId);

			// Phones and virus scanners can open links in messages, before the user does.

			for (int i = 0; i < 5; i++)
				Assert.IsTrue((await Login.OpenPage()).HasForm);

			Assert.AreEqual(0, Login.NrResults);
			Assert.IsTrue((await Login.EnterCode(Login.Code)).Ok);
			Assert.IsTrue((await Login.GetResult()).Ok);
		}

		/// <summary>
		/// The user can receive the message, and enter the code, before the service has been informed that the message has been sent.
		/// </summary>
		[TestMethod]
		public async Task Test_14_FastUser()
		{
			CodeResult? Result = null;

			FakeGatewayApi.Received = async (Message) => Result = await TestLogin.EnterCode(Message.Link!.PathAndQuery, Message.Code);

			TestLogin Login = await TestLogin.Start(Delayed: true);

			Assert.IsNotNull(Result);
			Assert.IsTrue(Result.Ok, Result.Message);
			Assert.IsTrue((await Login.GetResult()).Ok);
		}

		private static async Task<ServiceUnavailableException> AssertRefused(string Number, bool Delayed = false)
		{
			int NrMessages = FakeGatewayApi.NrMessages;
			ServiceUnavailableException ex = await Assert.ThrowsExactlyAsync<ServiceUnavailableException>(() =>
				TestLogin.Start(Number, Delayed: Delayed));

			Assert.AreEqual(NrMessages, FakeGatewayApi.NrMessages);

			return ex;
		}
	}
}
