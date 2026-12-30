namespace Malx_AI
{
    /// <summary>What the cat needs to know about the Workplace.</summary>
    public partial class WorkplaceView
    {
        private bool _lastRunFailed, _lastRunStopped, _lastRunAsks;
        private int _timesUndone;
        private string _pipelineStage = string.Empty;

        /// <summary>Told at once: a run can be over before anybody looks again.</summary>
        internal event System.Action? RunStartedOrEnded;

        internal CatSituation Situation => new(_isProcessing,
            Waiting: _isProcessing && (_agentPendingApproval != null || _pendingAskRequest != null),
            Failed: !_isProcessing && _lastRunFailed,
            Stopped: !_isProcessing && _lastRunStopped,
            Undone: _timesUndone,
            Asks: !_isProcessing && _lastRunAsks);

        /// <summary>What the run waits for or does, in one line.</summary>
        internal string SituationDetail =>
            _agentPendingApproval != null ? AgentApprovalTitleText.Text + (AgentApprovalDetailText.Text.Length > 0 ? ": " + AgentApprovalDetailText.Text.ReplaceLineEndings(" ") : string.Empty)
            : _pendingAskRequest is { } question ? question.Questions[System.Math.Clamp(_askPage, 0, question.Questions.Count - 1)].Text
            : _agentActivityLabel.Length > 0 ? _agentActivityLabel : _pipelineStage;

        private void ForgetLastRun()
        {
            _lastRunFailed = _lastRunStopped = _lastRunAsks = false;
            _pipelineStage = string.Empty;
        }
    }
}
