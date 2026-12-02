# Student password requirements

`MicrosoftPasswordProfile` sets the student's chosen Microsoft password with
`forceChangePasswordNextSignIn=false`, using the existing delegated service
account and the approved `User-PasswordProfile.ReadWrite.All` permission. Microsoft
enforces the password requirements for that request. A 204 response completes the
operation; no asynchronous status lookup is used. The controlled personal test
confirmed sign-in without another password change. On-premises writeback for this
method remains a separate follow-up and is not a blocker for the personal nonprod
activation pilot. Do not claim it has been verified.

Legacy `MicrosoftWriteback` mode uses the authentication-method reset API, which
requires another password change at sign-in. Its writeback flow enforces the
student's effective on-premises AD policy, including any fine-grained policy,
password history, minimum age, complexity and custom filters. The CampusFlow reset
page must not describe guessed tenant defaults as the complete student policy.

Both modes retain the student allowlist, verification, service identity and
one-use request controls. A lost reply offers sign-in without displaying a
failure or retrying the password write. Internal uncertainty is retained for
review; explicit policy rejections remain retryable within the existing bounds.

`Get-StudentPasswordPolicy.ps1` reads the effective AD policy for one selected student, falling back to that account's domain default when there is no fine-grained policy. Run it on a domain-connected Windows computer with the ActiveDirectory PowerShell module (RSAT), using a permitted signed-in account:

```powershell
.\Get-StudentPasswordPolicy.ps1 -StudentUserPrincipalName 'terryjdavis@my.nelson.edu'
```

If necessary, specify `-Server` with the appropriate domain/controller. It prints only policy settings as JSON; it neither changes policy nor resets a password. It does not export the student's profile, credentials, password hashes, SSN or verification answer. Review the resulting policy scope before using the values for every student. Custom filters and the banned-password list require separate confirmation from the AD administrator; the output does not claim to enumerate them.

After the settings are confirmed, show the applicable minimum length, complexity, history/reuse and minimum-age guidance on the password-entry page. Provider enforcement remains authoritative. A policy rejection must allow a bounded explicit retry with a different password, while a genuinely unconfirmed write must stay protected against duplicate submission. Do not claim that a generic policy rejection identifies a specific failed rule.

References:

- [Microsoft writeback policy enforcement](https://learn.microsoft.com/en-us/entra/identity/authentication/passwords-faq)
- [Effective user password policy](https://learn.microsoft.com/en-us/powershell/module/activedirectory/get-aduserresultantpasswordpolicy?view=windowsserver2025-ps)
- [Domain default password policy](https://learn.microsoft.com/en-us/powershell/module/activedirectory/get-addefaultdomainpasswordpolicy?view=windowsserver2025-ps)

## Approved student rollout

`PasswordRecovery:AllowAllEligibleStudents=true` permits eligible `@my.nelson.edu` accounts in the configured environment. When absent/false, the personal allowlist remains required. This setting does not bypass unique current Elements identity matching, imported unblocked legacy proof, saved security questions, account-enabled/member checks, or the directory-role check. The production and nonprod write flags remain mutually exclusive. The owner explicitly authorized all eligible students in both environments after the successful personal activation test.
