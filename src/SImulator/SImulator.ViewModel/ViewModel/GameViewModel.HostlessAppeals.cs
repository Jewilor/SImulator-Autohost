using SImulator.ViewModel.Contracts;
using SImulator.ViewModel.Model;
using SIUI.ViewModel;
using System.Globalization;

namespace SImulator.ViewModel;

public sealed partial class GameViewModel
{
    private PlayerInfo? _missedAnswerPlayer;
    private Task? _activeReview;
    private bool IsMissedAnswerReviewActive => _missedAnswerPlayer != null && _webAppealOwner != null &&
        (!_webAppealSubmitted || _activeReview is { IsCompleted: false });

    private void OpenMissedAnswerAppeal(PlayerInfo player)
    {
        var assessment = HostlessAssessments.LastOrDefault();
        if (assessment?.Player != player || _submittedWebAppeals.Contains(assessment.Id))
        {
            return;
        }

        _missedAnswerPlayer = player;
        _webAppealWindowId = Guid.NewGuid();
        _webAppealOwner = null;
        _webAppealSubmitted = false;
        SetAppealDeadline(Settings.Model.AppealPressSeconds);
        UpdateWebAppeals();
    }

    private bool CanAppeal(PlayerInfo player)
    {
        if (_isDisposed || _webAppealSubmitted || (_webAppealOwner != null && _webAppealOwner != player))
        {
            return false;
        }

        if (!HostlessAnswerRevealed)
        {
            if (_missedAnswerPlayer == player)
            {
                return HostlessCanBuzz && _appealClock.ElapsedMilliseconds < _appealDeadline;
            }

            return _liveWebAnswer?.Player == player && (_webAppealOwner == null || _appealClock.ElapsedMilliseconds < _appealDeadline);
        }

        return HostlessAppealsOpen &&
            _appealClock.ElapsedMilliseconds < _appealDeadline &&
            HostlessAssessments.Any(assessment => assessment.Player == player);
    }

    private IEnumerable<(Guid Id, PlayerInfo Player, HostlessAssessment? Assessment)> GetAppealTargets()
    {
        foreach (var assessment in HostlessAssessments)
        {
            if (assessment != _appeal && !_submittedWebAppeals.Contains(assessment.Id))
            {
                yield return (assessment.Id, assessment.Player, assessment);
            }
        }

        if (!HostlessAnswerRevealed)
        {
            foreach (var (player, answer, id) in _hostlessDirectAnswers)
            {
                if (!string.IsNullOrWhiteSpace(answer) && !_submittedWebAppeals.Contains(id))
                {
                    yield return (id, player, null);
                }
            }

            if (_liveWebAnswer is { } live && !_submittedWebAppeals.Contains(live.Id))
            {
                yield return (live.Id, live.Player, null);
            }
        }
    }

    private void UpdateWebAppeals()
    {
        var executor = _buttonManager?.TryGetCommandExecutor();
        if (executor == null)
        {
            return;
        }

        var targets = GetAppealTargets()
            .Where(item => Players.Contains(item.Player))
            .Select(item => new WebAppeal(Players.IndexOf(item.Player) + 1, item.Player.Name,
                HostlessAnswerRevealed ? item.Assessment?.Answer : null,
                HostlessAnswerRevealed ? item.Assessment?.Points : null))
            .OrderBy(item => item.Number).ToArray();

        foreach (var player in Players.Where(player => player.IsConnected && player.Id != null))
        {
            var window = targets.Length > 0 && CanAppeal(player)
                ? new WebAppealWindow(_webAppealWindowId, HostlessAnswerRevealed, _webAppealOwner == player, targets)
                : null;
            executor.SetAppeals(player.Id!, window);
        }
    }

    private HashSet<int>? ParsePlayerNumbers(string numbers)
    {
        if (numbers.Length is 0 or > 256)
        {
            return null;
        }

        var selected = new HashSet<int>();
        foreach (var part in numbers.Split(','))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length > 2 ||
                !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
                !int.TryParse(range[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var last) ||
                first < 1 || last < first || last > Players.Count)
            {
                return null;
            }

            for (var number = first; number <= last; number++)
            {
                selected.Add(number);
            }
        }

        return selected;
    }

    /// <summary>Claims a phase on the first click and submits the selected players on confirmation.</summary>
    public async Task<string?> TryAppealAsync(string connectionId, Guid windowId, string numbers)
    {
        var requester = Players.FirstOrDefault(player => player.IsConnected && player.Id == connectionId);
        if (requester == null || windowId != _webAppealWindowId || !CanAppeal(requester))
        {
            return null;
        }

        if (numbers.Length == 0)
        {
            if (_webAppealOwner != null)
            {
                return null;
            }

            _webAppealOwner = requester;
            if (_missedAnswerPlayer != null)
            {
                StopQuestionTimer_Executed(null);
            }

            SetAppealDeadline(Settings.Model.AppealEntrySeconds);
            PresentationController.ShowAppealNotice(requester.Name);
            UpdateWebAppeals();
            return "Оспаривание открыто";
        }

        if (_webAppealOwner != requester)
        {
            return null;
        }

        var selected = ParsePlayerNumbers(numbers);
        if (selected == null)
        {
            return "Укажите номера игроков, например 1, 2,3 или 1-5";
        }

        var targets = GetAppealTargets().Where(item => selected.Contains(Players.IndexOf(item.Player) + 1)).ToArray();
        if (targets.Length == 0)
        {
            return "У выбранных игроков нет ответов";
        }

        _webAppealSubmitted = true;
        var revealed = HostlessAnswerRevealed;
        var reviews = new List<Task<HostlessAssessment?>>();
        foreach (var (id, _, assessment) in targets)
        {
            _submittedWebAppeals.Add(id);
            if (assessment == null)
            {
                var pending = new TaskCompletionSource<HostlessAssessment?>();
                _pendingWebAppeals.Add(id, pending);
                reviews.Add(pending.Task);
            }
            else
            {
                reviews.Add(Task.FromResult<HostlessAssessment?>(assessment));
            }
        }

        UpdateWebAppeals();
        var review = ReviewWebAppealsAsync(reviews, revealed, _answerModelCancellation.Token);
        _activeReview = review;
        var results = await review;
        if (_isDisposed || results.Length == 0 || windowId != _webAppealWindowId)
        {
            return null;
        }

        if (revealed && _continuation == EndQuestion)
        {
            ScheduleHostlessAdvance(GetRemainingHostlessRevealMs());
        }
        else if (_missedAnswerPlayer != null && HostlessCanBuzz)
        {
            if (HostlessAssessments.Any(item => item.Factor > 0))
            {
                State = QuestionState.Normal;
                StopButtons();
                _gameActions.OnRightAnswer(!IsQuestionFinished);
            }
            else
            {
                RunQuestionTimer_Executed(null);
            }
        }

        return results.Length == 1 ? results[0] :
            string.Join("\n", results.Select((result, index) => $"{targets[index].Player.Name}: {result}"));
    }

    private async Task<string[]> ReviewWebAppealsAsync(
        List<Task<HostlessAssessment?>> reviews, bool revealed, CancellationToken cancellationToken)
    {
        var assessments = await Task.WhenAll(reviews);
        // Preserve the order of submissions, regardless of model latency or the order of player numbers.
        var verdicts = new decimal?[assessments.Length];
        for (var index = 0; index < assessments.Length; index++)
        {
            if (assessments[index] is { } assessment)
            {
                verdicts[index] = revealed ? 1m : await GetAppealVerdictAsync(assessment);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return [];
            }
        }

        var results = new string[assessments.Length];
        var winnerFound = false;
        for (var index = 0; index < assessments.Length; index++)
        {
            var assessment = assessments[index];
            if (assessment == null)
            {
                results[index] = "Ответ не отправлен";
                continue;
            }

            var verdict = verdicts[index];
            if (verdict is not > 0 || !Players.Contains(assessment.Player))
            {
                results[index] = "Оценка сохранена";
                continue;
            }

            var player = assessment.Player;
            var reward = IsCommonPrice ? Price : player.Stake;
            var factor = winnerFound ? 0m : Math.Max(assessment.Factor, verdict.Value);
            var points = (int)(reward * factor);
            if (!winnerFound)
            {
                Chooser = player;
                winnerFound = true;
            }

            if (factor == assessment.Factor && points == assessment.Points)
            {
                results[index] = "Оценка сохранена";
                continue;
            }

            player.Sum += points - assessment.Points;
            if (assessment.Factor < 0)
            {
                player.Wrong--;
            }
            else if (assessment.Factor > 0)
            {
                player.Right--;
            }

            if (factor > 0)
            {
                player.Right++;
            }

            PresentationController.PlayerIsRight(Players.IndexOf(player));
            _gameLogger.Write("Appeal: {0}, {1} → {2}", player.Name, assessment.Points, points);
            assessment.Factor = factor;
            assessment.Points = points;
            results[index] = $"Оценка изменена: {points:+0;-0;0}";
        }

        return results;
    }

    private Task<decimal?> GetAppealVerdictAsync(HostlessAssessment assessment)
    {
        var basicVerdict = JudgeHostlessAnswer(assessment.Answer);
        if (_hostlessNumericDeviation.HasValue || IsHostlessPointAnswer || LocalInfo.LayoutMode == LayoutMode.AnswerOptions)
        {
            return Task.FromResult<decimal?>(basicVerdict.HasValue ? (basicVerdict.Value ? 1m : -1m) : null);
        }

        return JudgeHostlessTextAsync(assessment.Answer, basicVerdict, isAppeal: true);
    }
}
