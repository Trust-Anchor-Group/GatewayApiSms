using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Waher.Content;
using Waher.Content.Html;
using Waher.Content.Markdown;
using Waher.IoTGateway;
using Waher.Networking.HTTP;
using Waher.Runtime.IO;
using Waher.Script;

namespace TAG.Service.GatewayApi
{
	/// <summary>
	/// Web service with the page where users log in, by entering a code sent to their mobile phones in an SMS message. The phone number is
	/// part of the address of the page: <c>/RemoteLogin/SMS/+46701234567?Id=...</c>
	/// </summary>
	internal class SmsLoginResource : HttpSynchronousResource, IHttpGetMethod, IHttpPostMethod
	{
		/// <summary>
		/// Name of resource.
		/// </summary>
		public const string Name = "/RemoteLogin/SMS";

		/// <summary>
		/// Query parameter that identifies the login.
		/// </summary>
		public const string IdParameter = "Id";

		// Events.js uses eval() to call the function an event is sent to, and Web Sockets to receive events.

		private const string contentSecurityPolicy = "frame-ancestors 'none'; default-src 'self'; script-src 'self' 'unsafe-eval'; " +
			"connect-src 'self' ws: wss:; img-src 'self' data:; object-src 'none'; base-uri 'none'; form-action 'self'";

		/// <summary>
		/// Web service with the page where users log in, by entering a code sent to their mobile phones in an SMS message. The phone number is
		/// part of the address of the page: <c>/RemoteLogin/SMS/+46701234567?Id=...</c>
		/// </summary>
		public SmsLoginResource()
			: base(Name)
		{
		}

		/// <summary>
		/// If the resource handles sub-paths.
		/// </summary>
		public override bool HandlesSubPaths => true;

		/// <summary>
		/// If the resource uses user sessions.
		/// </summary>
		public override bool UserSessions => false;

		/// <summary>
		/// If the GET method is allowed.
		/// </summary>
		public bool AllowsGET => true;

		/// <summary>
		/// If the POST method is allowed.
		/// </summary>
		public bool AllowsPOST => true;

		/// <summary>
		/// Executes the GET method on the resource. Returns the page where the user enters the code.
		/// </summary>
		/// <param name="Request">HTTP Request</param>
		/// <param name="Response">HTTP Response</param>
		/// <exception cref="HttpException">If an error occurred when processing the method.</exception>
		public async Task GET(HttpRequest Request, HttpResponse Response)
		{
			if (!TryGetLogin(Request, out SmsRemoteAuthentication Login))
			{
				await ReturnPage(Request, Response, null, SmsLoginStatus.TimedOut, InvalidLinkMessage);
				return;
			}

			SmsLoginStatus Status = Login.Status;

			if (Status != SmsLoginStatus.Pending || !await IsBlocked(Request, Response))
				await ReturnPage(Request, Response, Login, Status, GetMessage(Status));
		}

		/// <summary>
		/// Executes the POST method on the resource. Processes the code entered by the user.
		/// </summary>
		/// <param name="Request">HTTP Request</param>
		/// <param name="Response">HTTP Response</param>
		/// <exception cref="HttpException">If an error occurred when processing the method.</exception>
		public async Task POST(HttpRequest Request, HttpResponse Response)
		{
			ContentResponse Content = await Request.DecodeDataAsync();
			bool IsForm = false;
			string Entered = null;

			if (Content.HasError)
			{
				await Response.SendResponse(Content.Error is HttpException ? Content.Error : new BadRequestException(Content.Error.Message));
				return;
			}

			if (Content.Decoded is Dictionary<string, object> Json && Json.TryGetValue("Code", out object Obj))
				Entered = Obj as string;
			else if (Content.Decoded is Dictionary<string, string> Form)	// If scripts are not executed by the browser.
				IsForm = Form.TryGetValue("Code", out Entered);

			if (Entered is null)
			{
				await Response.SendResponse(new BadRequestException("Code missing."));
				return;
			}

			SmsLoginStatus Status;
			string Message;

			if (!TryGetLogin(Request, out SmsRemoteAuthentication Login))
			{
				Status = SmsLoginStatus.TimedOut;
				Message = InvalidLinkMessage;
			}
			else
			{
				if (await IsBlocked(Request, Response))
					return;

				if (TryGetDigits(Entered, out string Code))
				{
					Status = await Login.EnterCode(Code, Request.RemoteEndPoint);
					Message = Status == SmsLoginStatus.Pending ? GetIncorrectCodeMessage(Login.AttemptsLeft) : GetMessage(Status);
				}
				else
				{
					Status = Login.Status;
					Message = Status == SmsLoginStatus.Pending ? "Enter the six digits in the message." : GetMessage(Status);
				}
			}

			if (IsForm)
				await ReturnPage(Request, Response, Login, Status, Message);
			else
				await Response.Return(GetResult(Status, Message));
		}

		/// <summary>
		/// Tries to get the login the link was created for.
		/// </summary>
		/// <param name="Request">HTTP Request</param>
		/// <param name="Login">Login, if found.</param>
		/// <returns>If the login was found, and the link has not expired. The login can have ended.</returns>
		private static bool TryGetLogin(HttpRequest Request, out SmsRemoteAuthentication Login)
		{
			if (!string.IsNullOrEmpty(Request.SubPath) &&
				Request.Header.TryGetQueryParameter(IdParameter, out string Id))
			{
				string Number = Uri.UnescapeDataString(Request.SubPath.Substring(1));	// The plus sign can have been encoded.

				return SmsRemoteAuthentication.TryGetLogin(Id, Number, out Login);
			}

			Login = null;
			return false;
		}

		/// <summary>
		/// Checks if the remote endpoint of the user has been blocked, as a result of failed login attempts. If so, an error is returned.
		/// </summary>
		/// <param name="Request">HTTP Request</param>
		/// <param name="Response">HTTP Response</param>
		/// <returns>If the remote endpoint has been blocked.</returns>
		private static async Task<bool> IsBlocked(HttpRequest Request, HttpResponse Response)
		{
			DateTime? Next = await Gateway.LoginAuditor.GetEarliestLoginOpportunity(Request.RemoteEndPoint, "RemoteLogin");

			if (!Next.HasValue)
				return false;

			if (Next.Value == DateTime.MaxValue)
				await Response.SendResponse(new ForbiddenException("Remote Endpoint (" + Request.RemoteEndPoint + ") permanently blocked."));
			else
				await Response.SendResponse(new TooManyRequestsException("Too many failed login attempts. Try again later."));

			return true;
		}

		/// <summary>
		/// Gets the digits entered by the user. White space is ignored, as it can be included if the code is pasted.
		/// </summary>
		/// <param name="Entered">Text entered by the user.</param>
		/// <param name="Code">Code, if the user has entered six digits.</param>
		/// <returns>If the user has entered six digits.</returns>
		private static bool TryGetDigits(string Entered, out string Code)
		{
			StringBuilder sb = new StringBuilder();

			Code = null;

			foreach (char ch in Entered)
			{
				if (char.IsDigit(ch))
					sb.Append((int)char.GetNumericValue(ch));	// Some keyboards enter other digits than 0-9, for instance Arabic digits.
				else if (!char.IsWhiteSpace(ch))
					return false;
			}

			if (sb.Length != 6)
				return false;

			Code = sb.ToString();
			return true;
		}

		/// <summary>
		/// Gets the message to show to the user, given the status of the login.
		/// </summary>
		/// <param name="Status">Status of the login.</param>
		/// <returns>Message</returns>
		private static string GetMessage(SmsLoginStatus Status)
		{
			switch (Status)
			{
				case SmsLoginStatus.Successful:
					return "You are logged in. You can close this page, and return to where you asked to log in.";

				case SmsLoginStatus.Rejected:
					return "Too many incorrect codes have been entered. To get a new code, ask to log in again.";

				case SmsLoginStatus.TimedOut:
					return "The code was not entered in time. It could only be used during " + SmsRemoteAuthentication.TimeoutMinutes.ToString() +
						" minutes. To get a new code, ask to log in again.";

				case SmsLoginStatus.Pending:
				default:
					return string.Empty;
			}
		}

		private static string GetIncorrectCodeMessage(int AttemptsLeft)
		{
			if (AttemptsLeft == 1)
				return "The code is not correct. You can try once more.";
			else
				return "The code is not correct. You can try " + AttemptsLeft.ToString() + " more times.";
		}

		private static string InvalidLinkMessage
		{
			get
			{
				return "The link is not valid. Magic Links can only be used during " + SmsRemoteAuthentication.TimeoutMinutes.ToString() +
					" minutes. To get a new link, ask to log in again.";
			}
		}

		/// <summary>
		/// Gets an object that tells an open page that the login has ended.
		/// </summary>
		/// <param name="Status">Status of the login.</param>
		/// <returns>Object, to be encoded as JSON.</returns>
		public static Dictionary<string, object> GetResult(SmsLoginStatus Status)
		{
			return GetResult(Status, GetMessage(Status));
		}

		private static Dictionary<string, object> GetResult(SmsLoginStatus Status, string Message)
		{
			return new Dictionary<string, object>()
			{
				{ "Ok", Status == SmsLoginStatus.Successful },
				{ "Ended", Status != SmsLoginStatus.Pending },
				{ "Message", Message }
			};
		}

		private static async Task ReturnPage(HttpRequest Request, HttpResponse Response, SmsRemoteAuthentication Login, SmsLoginStatus Status,
			string Message)
		{
			bool Pending = Status == SmsLoginStatus.Pending;
			bool Ok = Status == SmsLoginStatus.Successful;
			Variables Variables = new Variables(
				new Variable("SmsPending", Pending),
				new Variable("SmsNumber", Login?.Number ?? string.Empty),
				new Variable("SmsPurpose", Login?.Purpose ?? string.Empty),
				new Variable("SmsMinutes", (double)SmsRemoteAuthentication.TimeoutMinutes),
				new Variable("SmsMessage", Message),
				new Variable("SmsMessageClass", Ok || string.IsNullOrEmpty(Message) ? string.Empty : "error"));
			MarkdownSettings Settings = new MarkdownSettings(Gateway.Emoji1_24x24, true, Variables)
			{
				RootFolder = Gateway.RootFolder
			};
			string FileName = Path.Combine(Gateway.RootFolder, "GatewayAPI", "SmsLogin.md");
			string Markdown = await Files.ReadAllTextAsync(FileName);
			MarkdownDocument Doc = await MarkdownDocument.CreateAsync(Markdown, Settings, FileName, string.Empty, Request.Header.GetURL());
			string Html = await Doc.GenerateHTML();

			if (!Pending && !Ok)
			{
				Response.StatusCode = NotFoundException.Code;
				Response.StatusMessage = NotFoundException.StatusMessage;
			}

			Gateway.Root?.SetDefaultResponseHeaders(Response);
			Response.SetHeader("Cache-Control", "max-age=0, no-cache, no-store");
			Response.SetHeader("Content-Security-Policy", contentSecurityPolicy);
			Response.SetHeader("Referrer-Policy", "same-origin");
			Response.SetHeader("X-Frame-Options", "DENY");
			Response.ContentType = HtmlCodec.DefaultContentType;

			await Response.Write(Html);
		}
	}
}
