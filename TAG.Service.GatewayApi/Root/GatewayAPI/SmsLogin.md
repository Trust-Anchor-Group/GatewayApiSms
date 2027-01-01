Title: Magic Link login
Description: Page where users log in, by entering a code sent to their mobile phones in an SMS message.
Date: 2027-01-01
Author: Peter Waher
Master: /MasterOAuth.md
Cache-Control: max-age=0, no-cache, no-store
JavaScript: /Events.js
JavaScript: /GatewayAPI/SmsLogin.js

========================================================================

{{
if !exists(SmsPending) then NotFound("The page is shown when a Magic Link is opened.");
}}

Magic Link login
===================

{{
if SmsPending then ]]
<form id="SmsLoginForm" method="post">

A message with a code of six digits has been sent to **((MarkdownEncode(SmsNumber) ))**. Enter the code to log in. The purpose of the login is:

> ((MarkdownEncode(SmsPurpose) ))

<p id="SmsLoginMessage" role="alert" class="((SmsMessageClass))">((MarkdownEncode(SmsMessage) ))</p>

<p>
<label for="Code">Code:</label>  
<input type="text" id="Code" name="Code" inputmode="numeric" autocomplete="one-time-code" maxlength="20" autofocus required title="The six digits in the message."/>
</p>

<button type="submit" id="SmsLoginButton" class="posButton">Log in</button>

The code can be used during ((SmsMinutes)) minutes. Never give it to anyone. If you are not logging in, close this page.

</form>
[[ else ]]
<p id="SmsLoginMessage" role="alert" class="((SmsMessageClass))">((MarkdownEncode(SmsMessage) ))</p>
[[
}}
