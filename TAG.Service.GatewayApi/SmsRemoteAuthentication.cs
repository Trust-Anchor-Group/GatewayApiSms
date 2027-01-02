using Paiwise;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Waher.Content;
using Waher.Events;
using Waher.IoTGateway;
using Waher.Networking.HTTP;
using Waher.Runtime.Cache;
using Waher.Runtime.IO;
using Waher.Security;
using Waher.Security.JWT;
using Waher.Security.LoginMonitor;

namespace TAG.Service.GatewayApi
{
	/// <summary>
	/// Status of a login using a code sent in an SMS message.
	/// </summary>
	internal enum SmsLoginStatus
	{
		/// <summary>
		/// The correct code has not been entered yet.
		/// </summary>
		Pending,

		/// <summary>
		/// The correct code has been entered.
		/// </summary>
		Successful,

		/// <summary>
		/// Too many incorrect codes have been entered.
		/// </summary>
		Rejected,

		/// <summary>
		/// The correct code was not entered in time.
		/// </summary>
		TimedOut
	}

	/// <summary>
	/// Contains the state of a remote authentication using a code, sent to a mobile phone number in an SMS message.
	/// </summary>
	internal class SmsRemoteAuthentication : IRemoteAuthentication
	{
		private const int minDigits = 7;			// Shorter numbers are not mobile phone numbers.
		private const int maxDigits = 15;			// ITU-T E.164, §6
		private const int maxPurposeLength = 120;	// In SMS messages. Long messages are divided into parts, that are paid for separately.
		private const int maxAttempts = 3;			// Number of incorrect codes, before the login fails.
		private const int maxCodesPerNumber = 5;	// Number of codes sent to a phone number in an hour, without a successful login.

		private static readonly TimeSpan codesInterval = TimeSpan.FromHours(1);
		private static readonly Cache<string, LinkedList<DateTime>> codesPerNumber = new Cache<string, LinkedList<DateTime>>(
			int.MaxValue, TimeSpan.MaxValue, codesInterval, true);
		private static readonly Cache<string, SmsRemoteAuthentication> logins = new Cache<string, SmsRemoteAuthentication>(
			int.MaxValue, Timeout, Timeout, true);

		private readonly object synchObj = new object();
		private readonly string number;
		private readonly string id;
		private readonly bool isValid;
		private EventHandlerAsync<RemoteAuthenticationEventArgs> callback;
		private object state;
		private string purpose;
		private string remoteEndPoint;
		private string code;
		private DateTime expires = DateTime.MinValue;
		private SmsLoginStatus status = SmsLoginStatus.Pending;
		private int nrIncorrect = 0;
		private bool linkReturned = false;
		private bool linkInMessage = false;

		static SmsRemoteAuthentication()
		{
			logins.Removed += Logins_Removed;
		}

		/// <summary>
		/// Contains the state of a remote authentication using a code, sent to a mobile phone number in an SMS message.
		/// </summary>
		/// <param name="Number">Mobile phone number, in international number format.</param>
		public SmsRemoteAuthentication(string Number)
		{
			this.number = Number ?? string.Empty;
			this.isValid = IsValidNumber(this.number);
			this.id = Base64Url.Encode(Gateway.NextBytes(16));
		}

		/// <summary>
		/// For how long a code can be used. It is the same time as the Remote Login API waits for other types of logins.
		/// </summary>
		private static TimeSpan Timeout => TimeSpan.FromMinutes(5);

		/// <summary>
		/// For how many minutes a code can be used.
		/// </summary>
		public static int TimeoutMinutes => (int)Timeout.TotalMinutes;

		/// <summary>
		/// Key identifying the remote authentication.
		/// </summary>
		public string Key => this.number;

		/// <summary>
		/// Mobile phone number of the user.
		/// </summary>
		public string Number => this.number;

		/// <summary>
		/// Purpose of the login, as one row of text.
		/// </summary>
		public string Purpose => this.purpose;

		/// <summary>
		/// Status of the login.
		/// </summary>
		public SmsLoginStatus Status
		{
			get
			{
				lock (this.synchObj)
				{
					return this.status;
				}
			}
		}

		/// <summary>
		/// Number of times the user can still try to enter the correct code.
		/// </summary>
		public int AttemptsLeft
		{
			get
			{
				lock (this.synchObj)
				{
					return maxAttempts - this.nrIncorrect;
				}
			}
		}

		/// <summary>
		/// Address of the page where the user enters the code.
		/// </summary>
		private string LocalResource => SmsLoginResource.Name + "/" + this.number;

		/// <summary>
		/// Magic Link to the page where the user enters the code. The identifier makes sure the page can only be opened by someone who has
		/// received the link, and that a code can only be used for the login it was created for.
		/// </summary>
		private string Link => Gateway.GetUrl(this.LocalResource + "?" + SmsLoginResource.IdParameter + "=" + this.id);

		/// <summary>
		/// Checks if the remote address is valid.
		/// </summary>
		/// <returns>If valid.</returns>
		public Task<bool> IsValidAddress()
		{
			return Task.FromResult(this.isValid);
		}

		/// <summary>
		/// Checks if a Legal Id is available for the remote ID.
		/// </summary>
		/// <returns>If available.</returns>
		public Task<bool> IsLegalIdAvailable()
		{
			return Task.FromResult(true);	// Not needed. The user is identified by the phone number.
		}

		/// <summary>
		/// Checks is the remote address is permitted to perform the requested operation.
		/// </summary>
		/// <param name="User">User performing the remote authentication.</param>
		/// <returns>If permitted.</returns>
		public Task<bool> IsPermitted(IUser User)
		{
			return Task.FromResult(this.isValid);	// The Remote Login API has checked the privilege for the address type.
		}

		/// <summary>
		/// Gets a Challenge URI to send to the requestor of the remote authentication.
		/// </summary>
		/// <param name="Purpose">Purpose message to send to the remote party being
		/// authenticated.</param>
		/// <param name="RemoteEndPoint">Remote EndPoint of the requestor of the
		/// remote authentication.</param>
		/// <returns>URI, if challenge URI is used, or null otherwise.</returns>
		/// <remarks>
		/// The Remote Login API calls this method before the authentication is started, and every time the requestor polls for the result. If
		/// the requestor cannot receive the link, since the response is delayed until the login has ended, the method is not called until the
		/// authentication has been started. The link is then sent to the user instead, and is not returned.
		/// </remarks>
		public Task<Uri> GetChallengeUri(string Purpose, string RemoteEndPoint)
		{
			if (this.linkInMessage)
				return Task.FromResult<Uri>(null);

			this.linkReturned = true;

			return Task.FromResult(new Uri(this.Link));
		}

		/// <summary>
		/// Starts the remote authentication process.
		/// </summary>
		/// <param name="Purpose">Purpose message to send to the remote party being
		/// authenticated.</param>
		/// <param name="RemoteEndPoint">Remote EndPoint of the requestor of the
		/// remote authentication.</param>
		/// <param name="Callback">Method to call when remote authentication is completed.</param>
		/// <param name="State">State object to pass on to callback method.</param>
		/// <returns>String Identifier of remote authentication process.</returns>
		/// <remarks>
		/// If <see cref="GetChallengeUri(string, string)"/> has not been called before, the requestor does not receive the link to the page
		/// where the code is entered. The SMS message then contains the link.
		/// </remarks>
		public async Task<string> Start(string Purpose, string RemoteEndPoint,
			EventHandlerAsync<RemoteAuthenticationEventArgs> Callback, object State)
		{
			if (!this.isValid)
				throw new InvalidOperationException("Invalid phone number.");

			if (!TryCountCode(this.number))
			{
				Log.Warning("Login using SMS refused. Too many codes have been sent to the phone number, without a successful login.",
					this.number, RemoteEndPoint, "SmsLoginRefused");

				throw new ServiceUnavailableException("Too many codes have been sent to the phone number. Try again in an hour.");
			}

			this.purpose = ToOneRow(Purpose);
			this.remoteEndPoint = RemoteEndPoint;
			this.code = Gateway.NextInteger(1000000).ToString("D6", CultureInfo.InvariantCulture);
			this.linkInMessage = !this.linkReturned;
			this.callback = Callback;
			this.state = State;
			this.expires = DateTime.UtcNow.Add(Timeout);

			logins[this.id] = this;		// The user can open a link in the message, as soon as the message has been received.

			try
			{
				ServiceConfiguration Configuration = await ServiceConfiguration.GetCurrent();
				string Message = GetMessage(this.code, this.purpose, this.linkInMessage ? this.Link : null);

				await GatewayApiService.SendSMS(Configuration.LoginSender, Message, this.number);
			}
			catch (Exception ex)
			{
				UncountCode(this.number);

				this.callback = null;		// The requestor is informed by the exception below.
				logins.Remove(this.id);

				// The message of an HTTP exception is the name of the status. The reason is found in its content.

				string Reason = (ex is HttpException HttpException ? await HttpException.GetContentObjectAsync() as string : null) ?? ex.Message;

				Log.Error("Unable to send an SMS message with a code to log in: " + Reason, this.number, RemoteEndPoint, "SmsLoginFailed",
					EventLevel.Medium, string.Empty, string.Empty, Log.CleanStackTrace(ex.StackTrace));

				throw new ServiceUnavailableException("Unable to send an SMS message to the phone number.");
			}

			return Base64Url.Encode(Gateway.NextBytes(32));
		}

		/// <summary>
		/// Creates the text of the SMS message.
		/// </summary>
		/// <param name="Code">Code</param>
		/// <param name="Purpose">Purpose of the login.</param>
		/// <param name="Link">Link to the page where the code is entered, or null if the requestor opens the page.</param>
		/// <returns>Text</returns>
		private static string GetMessage(string Code, string Purpose, string Link)
		{
			StringBuilder sb = new StringBuilder();

			sb.Append(Code);
			sb.Append(" is your code to log in. Purpose: ");

			if (Purpose.Length <= maxPurposeLength)
				sb.Append(Purpose);
			else
			{
				int c = maxPurposeLength - 1;

				if (char.IsHighSurrogate(Purpose[c - 1]))
					c--;

				sb.Append(Purpose, 0, c);
				sb.Append('…');
			}

			sb.Append("\nEnter it within ");
			sb.Append(TimeoutMinutes);
			sb.Append(" minutes");

			if (string.IsNullOrEmpty(Link))
				sb.Append(". ");
			else
			{
				sb.Append(" here:\n");		// The link has its own row, so that phones recognize all of it, and nothing else.
				sb.Append(Link);
				sb.Append('\n');
			}

			sb.Append("Never give it to anyone. If you are not logging in, ignore this message.");

			return sb.ToString();
		}

		/// <summary>
		/// Replaces line breaks and control characters in a text, so that the text only occupies the row it is displayed on.
		/// </summary>
		/// <param name="Text">Text provided by the requestor.</param>
		/// <returns>Text, as one row.</returns>
		private static string ToOneRow(string Text)
		{
			StringBuilder sb = new StringBuilder();
			bool Space = false;

			foreach (char ch in Text ?? string.Empty)
			{
				if (char.IsWhiteSpace(ch) || char.IsControl(ch))
					Space = true;
				else
				{
					if (Space)
					{
						if (sb.Length > 0)
							sb.Append(' ');

						Space = false;
					}

					sb.Append(ch);
				}
			}

			return sb.ToString();
		}

		/// <summary>
		/// Tries to get the login a link was created for.
		/// </summary>
		/// <param name="Id">Identifier in the link.</param>
		/// <param name="Number">Phone number in the link.</param>
		/// <param name="Login">Login, if found.</param>
		/// <returns>If the login was found, and the link has not expired. The login can have ended.</returns>
		public static bool TryGetLogin(string Id, string Number, out SmsRemoteAuthentication Login)
		{
			if (!string.IsNullOrEmpty(Id) &&
				logins.TryGetValue(Id, out Login) &&
				Login.number == Number &&
				Login.expires > DateTime.UtcNow)	// The cache removes old logins regularly, and informs the requestor.
			{
				return true;
			}

			Login = null;
			return false;
		}

		/// <summary>
		/// Processes a code entered by the user. If the code is correct, the login is concluded. After too many incorrect codes, the login
		/// fails.
		/// </summary>
		/// <param name="Code">Code entered by the user.</param>
		/// <param name="RemoteEndPoint">Remote EndPoint of the user.</param>
		/// <returns>Status of the login, after the code has been processed. If still pending, the code was not correct.</returns>
		public async Task<SmsLoginStatus> EnterCode(string Code, string RemoteEndPoint)
		{
			SmsLoginStatus Result;

			lock (this.synchObj)
			{
				if (this.status != SmsLoginStatus.Pending)
					return this.status;

				if (this.expires <= DateTime.UtcNow)
					return SmsLoginStatus.TimedOut;		// The requestor is informed when the cache removes the login.

				if (Code == this.code)
					Result = SmsLoginStatus.Successful;
				else
				{
					this.nrIncorrect++;
					if (this.nrIncorrect < maxAttempts)
						return SmsLoginStatus.Pending;

					Result = SmsLoginStatus.Rejected;
				}

				this.status = Result;
			}

			if (Result == SmsLoginStatus.Successful)
			{
				codesPerNumber.Remove(this.number);

				// A token from the Neuron can also be used to log in to the Neuron, if its subject is the name of a user, or the address of
				// an account. As a URI, the phone number is never the name of a user or an account. It has no roles or privileges.

				await this.End(new RemoteAuthenticationEventArgs(this.state,
					new KeyValuePair<string, object>(JwtClaims.Subject, "tel:" + this.number),
					new KeyValuePair<string, object>(JwtClaims.PhoneNumber, this.number),
					new KeyValuePair<string, object>(JwtClaims.PhoneNumberVerified, true)));
			}
			else
			{
				// The Remote Login API counts the failure for the endpoint provided by the requestor. It is not always the endpoint where
				// the codes were entered.

				if (RemoteEndPoint.RemovePortNumber() != this.remoteEndPoint.RemovePortNumber())
				{
					LoginAuditor.Fail("Login using SMS failed: Too many incorrect codes were entered.",
						this.number, RemoteEndPoint, "RemoteLogin", LoginAuditor.ResourceTag(this.LocalResource));
				}

				await this.End(new RemoteAuthenticationEventArgs(this.state,
					"Remote API Login failed: Too many incorrect codes were entered.", true));
			}

			return Result;
		}

		private static async Task Logins_Removed(object Sender, CacheItemEventArgs<string, SmsRemoteAuthentication> e)
		{
			SmsRemoteAuthentication Login = e.Value;

			lock (Login.synchObj)
			{
				if (Login.status != SmsLoginStatus.Pending)
					return;

				Login.status = SmsLoginStatus.TimedOut;
			}

			await Login.End(new RemoteAuthenticationEventArgs(Login.state,
				"Remote API Login failed: The code was not entered in time.", false));
		}

		/// <summary>
		/// Informs the requestor, and open pages, that the login has ended. Is only called once.
		/// </summary>
		/// <param name="e">Result of the login.</param>
		private async Task End(RemoteAuthenticationEventArgs e)
		{
			// The user does not have to wait for the requestor. It can take time to inform it, if it uses a callback URL.

			Task _ = this.callback.Raise(this, e);

			string[] TabIDs = ClientEvents.GetTabIDsForLocation(this.LocalResource, SmsLoginResource.IdParameter, this.id);

			if (TabIDs.Length > 0)
				await ClientEvents.PushEvent(TabIDs, "SmsLoginEnded", JSON.Encode(SmsLoginResource.GetResult(this.Status), false), true);
		}

		/// <summary>
		/// Counts a code sent to a phone number. Codes only have six digits, and the one who asks to log in gets the link to the page where the
		/// code is entered. Without a limit, it would be possible to log in using the phone number of somebody else, by asking for new codes,
		/// and guessing, many times.
		/// </summary>
		/// <param name="Number">Phone number</param>
		/// <returns>If a code can be sent to the phone number.</returns>
		private static bool TryCountCode(string Number)
		{
			lock (codesPerNumber)
			{
				if (!codesPerNumber.TryGetValue(Number, out LinkedList<DateTime> Sent))
					codesPerNumber[Number] = Sent = new LinkedList<DateTime>();

				DateTime Now = DateTime.UtcNow;

				while (Sent.Count > 0 && Now.Subtract(Sent.First.Value) >= codesInterval)
					Sent.RemoveFirst();

				if (Sent.Count >= maxCodesPerNumber)
					return false;

				Sent.AddLast(Now);

				return true;
			}
		}

		/// <summary>
		/// Called if a counted code could not be sent.
		/// </summary>
		/// <param name="Number">Phone number</param>
		private static void UncountCode(string Number)
		{
			lock (codesPerNumber)
			{
				if (codesPerNumber.TryGetValue(Number, out LinkedList<DateTime> Sent) && Sent.Count > 0)
					Sent.RemoveLast();
			}
		}

		/// <summary>
		/// Checks that a phone number has international number format: A plus sign, followed by the country code and the rest of the number,
		/// without separators (ITU-T E.164).
		/// </summary>
		/// <param name="Number">Phone number</param>
		/// <returns>If the number has a correct format.</returns>
		private static bool IsValidNumber(string Number)
		{
			int i, c = Number.Length;

			if (c < minDigits + 1 || c > maxDigits + 1 || Number[0] != '+' || Number[1] == '0')
				return false;

			for (i = 1; i < c; i++)
			{
				if (Number[i] < '0' || Number[i] > '9')
					return false;
			}

			return true;
		}
	}
}
