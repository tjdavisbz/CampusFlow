using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CampusFlow.AccountRecovery;
using CampusFlow.Web.AccountRecovery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Volo.Abp.Auditing;

namespace CampusFlow.Web.Pages.Account;

[Authorize, RequireHttps, DisableAuditing, AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SecurityQuestionModel(StudentRecoveryQuestionAccess access,
    IAccountRecoveryVerificationStore verifications, IAccountRecoveryQuestionStore questions) : CampusFlowPageModel
{
    public static IReadOnlyDictionary<int, string> Choices { get; } = new Dictionary<int, string>
    {
        [1000001] = "What was the name of your first pet?",
        [1000002] = "What was the name of your elementary school?",
        [1000003] = "In what city did your parents meet?",
        [1000004] = "What was the name of your childhood best friend?",
        [1000005] = "What was the name of your first employer?"
    };
    [BindProperty, DisableAuditing] public QuestionInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public string? CurrentQuestion { get; private set; }
    public bool HasQuestion { get; private set; }
    public bool Unavailable { get; private set; }
    public string? Feedback { get; private set; }
    public bool Saved { get; private set; }
    public string ContinueUrl => Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/";

    public async Task<IActionResult> OnGetAsync()
    {
        NoStore();
        var uid = await access.OwnStudentUidAsync(HttpContext.RequestAborted);
        if (uid is null) return Forbid();
        await LoadAsync(uid.Value);
        return Page();
    }
    public async Task<IActionResult> OnPostAsync()
    {
        NoStore();
        var uid = await access.OwnStudentUidAsync(HttpContext.RequestAborted);
        if (uid is null) { Clear(); return Forbid(); }
        try
        {
            if (!Choices.TryGetValue(Input.QuestionId, out var question) || string.IsNullOrWhiteSpace(Input.Answer) ||
                Input.Answer.Trim().Length < 3 || Input.Answer.Length > 500 ||
                !string.Equals(Input.Answer, Input.Confirmation, StringComparison.Ordinal))
                Feedback = "Choose a question and enter the same answer twice. Use at least three characters.";
            else
            {
                Saved = await questions.SaveAsync(uid.Value, Input.Fingerprint, Input.QuestionId, question,
                    Input.CurrentAnswer, Input.Answer, HttpContext.RequestAborted);
                Feedback = Saved ? "Your security question was saved." :
                    "Your current answer did not match, or your security question changed. Check your answer and try again.";
            }
        }
        catch (Exception) when (!HttpContext.RequestAborted.IsCancellationRequested)
        { Feedback = "Your security question could not be saved. Please try again or contact Nelson IT."; }
        finally { Clear(); }
        await LoadAsync(uid.Value);
        return Page();
    }
    private async Task LoadAsync(int uid)
    {
        try
        {
            var proof = await verifications.GetAsync(uid, HttpContext.RequestAborted);
            Unavailable = proof?.IsBlocked == true;
            HasQuestion = proof?.QuestionId.HasValue == true;
            CurrentQuestion = proof?.Question;
            Input.Fingerprint = proof?.SourceFingerprint;
        }
        catch (Exception) when (!HttpContext.RequestAborted.IsCancellationRequested) { Unavailable = true; }
    }
    private void Clear()
    {
        Input.Answer = ""; Input.Confirmation = ""; Input.CurrentAnswer = "";
        Input = new(); ModelState.Clear();
    }
    private void NoStore()
    {
        Response.Headers.CacheControl = "private, no-store, max-age=0";
        Response.Headers["X-Frame-Options"] = "DENY";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
    [DisableAuditing]
    public sealed class QuestionInput
    {
        public int QuestionId { get; set; }
        public string? Fingerprint { get; set; }
        public string CurrentAnswer { get; set; } = "";
        public string Answer { get; set; } = "";
        public string Confirmation { get; set; } = "";
        public override string ToString() => "Security question input [redacted]";
    }
}
