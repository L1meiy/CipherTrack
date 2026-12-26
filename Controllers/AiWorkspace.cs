using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace CipherTrack.Controllers;

public partial class AiController
{
    private async Task<IActionResult> AnswerAsync(Ctx ctx, string action, string instruction, string data, string scope)
    {
        if (_ai.TryTake(ctx.Me.Id) is string limit) return Json(new { ok = false, error = limit });
        var result = await _ai.ChatAsync([
            new AiMsg("system", Style + " " + instruction),
            new AiMsg("user", data)
        ], maxTokens: 1100, ct: HttpContext.RequestAborted, speed: AiSpeed.Long);
        Audit(ctx, action, scope);
        return result.Ok ? Json(new { ok = true, text = result.Text }) : Json(new { ok = false, error = result.Error });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CatchUp(int hours = 24, long sinceMs = 0)
    {
        var (ctx, error) = await PrepareAsync(true);
        if (ctx == null) return Json(new { ok = false, error });
        var access = await _chat.GetAccessAsync(ctx.Me.Id);
        if (access == null || access.Org.Id != ctx.Org!.Id) return Forbid();

        var now = DateTimeOffset.Now;
        var since = sinceMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(sinceMs, now.AddDays(-7).ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds())).LocalDateTime
            : now.AddHours(-Math.Clamp(hours, 1, 168)).LocalDateTime;
        var ids = (await _chat.GetVisibleChannelsAsync(access)).Select(c => c.Id).ToList();
        var messages = await _db.ChatMessages.AsNoTracking()
            .Where(m => ids.Contains(m.ChannelId) && m.UserId != ctx.Me.Id && m.CreatedAt >= since
                && m.Channel!.Type != ChatService.DmType && m.Text != ""
                && !_db.ChannelReads.Any(r => r.UserId == ctx.Me.Id && r.ChannelId == m.ChannelId && r.LastReadId >= m.Id))
            .OrderByDescending(m => m.Id).Take(60)
            .Select(m => new { m.CreatedAt, Channel = m.Channel!.Name, Author = m.User!.Name, m.Text }).ToListAsync();
        var tasks = await _db.OrgTasks.AsNoTracking()
            .Where(t => t.OrganizationId == ctx.Org.Id && t.AssigneeId == ctx.Me.Id && t.UpdatedAt >= since)
            .OrderByDescending(t => t.UpdatedAt).Take(20).ToListAsync();
        var meetings = await _db.OrgMeetings.AsNoTracking()
            .Where(m => m.OrganizationId == ctx.Org.Id && m.CreatedAt >= since &&
                (m.DepartmentId == null || m.DepartmentId == ctx.Me.DepartmentId || m.CreatedById == ctx.Me.Id))
            .OrderBy(m => m.StartsAt).Take(20).ToListAsync();
        var data = new StringBuilder();
        foreach (var m in messages.AsEnumerable().Reverse())
            data.AppendLine($"{m.CreatedAt.L():dd.MM HH:mm} #{m.Channel} {m.Author}: {AiService.Clip(m.Text, 260)}");
        foreach (var t in tasks) data.AppendLine($"Изменена моя задача: {t.Title}, {t.Status}, срок {t.DueAt:dd.MM}");
        foreach (var m in meetings) data.AppendLine($"Новая встреча: {m.Title} {m.StartsAt:dd.MM HH:mm}");
        if (data.Length == 0) return Json(new { ok = true, text = "За выбранное время новых событий нет." });
        return await AnswerAsync(ctx, "AI_CATCHUP",
            $"Сводка с {since.L():dd.MM HH:mm} по непрочитанным сообщениям, изменённым задачам и новым встречам. Выдели решения, вопросы ко мне и ближайшие сроки. Укажи каналы. Мое имя в данных ниже.",
            $"Моё имя: {Name(ctx.Me)}\n{data}", $"messages={messages.Count}");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DayPlan()
    {
        var (ctx, error) = await PrepareAsync(true);
        if (ctx == null) return Json(new { ok = false, error });
        var now = UserTime.Now;
        var start = now.Date;
        var end = start.AddDays(1);
        var tasks = await _db.OrgTasks.AsNoTracking()
            .Where(t => t.OrganizationId == ctx.Org!.Id && t.AssigneeId == ctx.Me.Id && t.Status != "done")
            .OrderByDescending(t => t.DueAt <= start).ThenByDescending(t => t.Priority == "urgent")
            .ThenByDescending(t => t.Priority == "high").ThenBy(t => t.DueAt == null).ThenBy(t => t.DueAt)
            .Take(60).ToListAsync();
        var meetings = await _db.OrgMeetings.AsNoTracking().Where(m => m.OrganizationId == ctx.Org!.Id &&
            m.StartsAt >= start.AddHours(-4) && m.StartsAt < end &&
            (m.DepartmentId == null || m.DepartmentId == ctx.Me.DepartmentId || m.CreatedById == ctx.Me.Id))
            .OrderBy(m => m.StartsAt).ToListAsync();
        var data = new StringBuilder($"Сейчас {now:dd.MM.yyyy HH:mm}\n");
        foreach (var m in meetings.Where(m => m.StartsAt.AddMinutes(m.DurationMinutes) > now))
            data.AppendLine($"Занято {m.StartsAt:HH:mm}–{m.StartsAt.AddMinutes(m.DurationMinutes):HH:mm} {m.Title}");
        foreach (var t in tasks)
            data.AppendLine($"Задача: {t.Title}, {t.Priority}, {t.Status}, срок {t.DueAt:dd.MM.yyyy}");
        return await AnswerAsync(ctx, "AI_DAYPLAN",
            "Предложи план на оставшуюся часть сегодняшнего дня по времени. Не занимай слоты встреч, отметь пересечения. Сначала срочные и просроченные задачи. Оценки длительности пометь как примерные. Укажи, что можно перенести.",
            AiService.Clip(data.ToString(), 24000), $"tasks={tasks.Count}");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Document(int id, string? question)
    {
        var (ctx, error) = await PrepareAsync(true);
        if (ctx == null) return Json(new { ok = false, error });
        question = question?.Trim();
        if (string.IsNullOrEmpty(question) || question.Length > 1200)
            return Json(new { ok = false, error = "Введите вопрос до 1200 символов" });
        var doc = await _db.OrgDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && d.OrganizationId == ctx.Org!.Id);
        if (doc == null) return Json(new { ok = false, error = "Файл недоступен" });
        if (!DocumentText.Supports(doc.Name)) return Json(new { ok = false, error = "Нужен PDF, DOCX или текстовый файл" });
        var text = DocumentText.Read(doc.Data, doc.Name, question);
        if (text.Length == 0) return Json(new { ok = false, error = "Не удалось извлечь текст. Проверьте формат файла. Сканы без текстового слоя не поддерживаются." });
        return await AnswerAsync(ctx, "AI_DOCUMENT",
            "Ответь на вопрос только по фрагментам файла. Сошлись на номерах фрагментов или страниц и приведи короткую цитату. Если информации мало, явно сообщи.",
            $"Вопрос: {question}\nФайл: {doc.Name}\nФрагменты:\n{text}", $"document={id}");
    }
}
