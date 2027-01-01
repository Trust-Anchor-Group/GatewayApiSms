// Sends the code entered by the user to the server. The page is not reloaded. Most browsers only let a script close a page, if the
// page was opened by a script, or if it is the first page in its tab.

async function SmsLoginSendCode(Event)
{
	Event.preventDefault();

	var Input = document.getElementById("Code");
	var Button = document.getElementById("SmsLoginButton");

	Button.disabled = true;

	try
	{
		var Result = await CallServer(window.location.href, { "Code": Input.value });

		if (Result.Ended)
			SmsLoginEnded(Result);
		else
		{
			SmsLoginShowMessage(Result.Message, "error");
			Input.value = "";
			Input.focus();
		}
	}
	catch (e)
	{
		SmsLoginShowMessage(e.message || "The server could not be reached. Try again.", "error");
	}

	Button.disabled = false;
}

// Called when the login has ended. The server also sends this event to the page (see /Events.js), for instance if the code has not been
// entered in time.

function SmsLoginEnded(Data)
{
	var Form = document.getElementById("SmsLoginForm");

	CloseEvents();

	if (Form)
		Form.replaceWith(document.getElementById("SmsLoginMessage"));

	SmsLoginShowMessage(Data.Message, Data.Ok ? "" : "error");

	if (Data.Ok)
		window.close();
}

function SmsLoginShowMessage(Message, ClassName)
{
	var Element = document.getElementById("SmsLoginMessage");

	Element.innerText = Message;
	Element.className = ClassName;
}

window.addEventListener("load", function ()
{
	var Form = document.getElementById("SmsLoginForm");

	if (!window.CallServer)		// If /Events.js could not be loaded, the browser posts the form, and shows the page that is returned.
		return;

	if (Form)
		Form.addEventListener("submit", SmsLoginSendCode);
	else
		CloseEvents();	// The login has ended.
});
