using System.Security.Cryptography;
using System.Text.Json;
using CipherTrack.Controllers;
using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services
{
    /// <summary>
    /// Демо-организация с выдуманной компанией: сотрудники, роли, отделы, каналы с перепиской, проекты, задачи и касса.
    /// Все люди и данные выдуманы. Аккаунты узнаются по логину с префиксом «demo.» и почте @example.com.
    /// </summary>
    public static class DemoOrg
    {
        public const string LoginPrefix = "demo.";
        public const string OwnerLogin = "demo.sokolova";
        public const string OrgName = "Пиксель и Ко";

        private sealed record Person(string Key, string Name, string Title, string[] Roles, bool Admin = false,
            string Status = "", string Presence = "", int Gradient = 0);

        private static readonly Person[] People =
        {
            new("sokolova", "Анна Соколова", "Генеральный директор", Array.Empty<string>(), Admin: true, Status: "Планирую 2027 год", Gradient: 0),
            new("orlov", "Дмитрий Орлов", "Технический директор", new[] { "Руководитель", "Разработчик" }, Status: "Ревью до 18:00", Gradient: 1),
            new("belova", "Мария Белова", "Менеджер проектов", new[] { "Менеджер проектов" }, Status: "На созвоне с клиентом", Presence: "dnd", Gradient: 2),
            new("lebedev", "Игорь Лебедев", "Frontend-разработчик", new[] { "Разработчик" }, Gradient: 3),
            new("morozova", "Ксения Морозова", "Backend-разработчик", new[] { "Разработчик" }, Status: "Чиню прод 🔧", Gradient: 4),
            new("kozlov", "Павел Козлов", "Backend-разработчик", new[] { "Разработчик" }, Gradient: 5),
            new("novikova", "Елена Новикова", "Арт-директор", new[] { "Руководитель", "Дизайнер" }, Gradient: 6),
            new("volkov", "Никита Волков", "UI/UX-дизайнер", new[] { "Дизайнер" }, Status: "В потоке, пишите в чат", Gradient: 7),
            new("fedorova", "Ольга Фёдорова", "Главный бухгалтер", new[] { "Бухгалтер" }, Gradient: 0),
            new("pavlov", "Сергей Павлов", "Руководитель продаж", new[] { "Руководитель" }, Status: "На встрече до 15:00", Gradient: 1),
            new("smirnova", "Алина Смирнова", "Маркетолог", new[] { "Сотрудник" }, Gradient: 2),
            new("zaitseva", "Виктория Зайцева", "HR-менеджер", new[] { "HR-менеджер" }, Status: "В отпуске до 25 декабря", Gradient: 3),
            new("gusev", "Тимур Гусев", "Стажёр-разработчик", new[] { "Сотрудник" }, Gradient: 4),
        };

        private static readonly string[] Banners =
        {
            "linear-gradient(135deg,#0078d4,#00bcf2)",
            "linear-gradient(135deg,#b05cfc,#e24d8b)",
            "linear-gradient(135deg,#16c60c,#00a888)",
            "linear-gradient(135deg,#ff8c00,#e74856)",
            "linear-gradient(135deg,#338ced,#9887ef)",
            "linear-gradient(135deg,#d28e05,#f7cc1a)",
            "linear-gradient(135deg,#e24d8b,#ff8c00)",
            "linear-gradient(135deg,#00bcf2,#16c60c)",
        };

        /// <summary>Демо-организация, если она уже создана.</summary>
        public static async Task<Organization?> FindAsync(AppDbContext db)
        {
            var ownerId = await db.Users.Where(u => u.Login == OwnerLogin).Select(u => (int?)u.Id).FirstOrDefaultAsync();
            if (ownerId == null) return null;
            return await db.Organizations.FirstOrDefaultAsync(o => o.OwnerId == ownerId.Value);
        }

        /// <summary>Создаёт демо-организацию. Возвращает её и общий пароль всех демо-аккаунтов.</summary>
        public static async Task<(Organization Org, string Password)> CreateAsync(AppDbContext db)
        {
            var logins = People.Select(p => LoginPrefix + p.Key).ToList();
            if (await db.Users.AnyAsync(u => logins.Contains(u.Login)))
                throw new InvalidOperationException("Демо-аккаунты уже есть. Сначала удалите старое демо.");

            var password = "Demo-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            var hash = Passwords.Hash(password);

            string code;
            do code = "CT-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
            while (await db.Organizations.AnyAsync(o => o.InviteCode == code));

            var clock = new Clock();

            // ----- Люди -----
            var users = new Dictionary<string, User>();
            for (var i = 0; i < People.Length; i++)
            {
                var p = People[i];
                var u = new User
                {
                    Name = p.Name,
                    Login = LoginPrefix + p.Key,
                    Email = $"{p.Key}@pixel-demo.example.com",
                    PasswordHash = hash,
                    OrgCode = code,
                    IsAdmin = p.Admin,
                    Role = p.Roles.FirstOrDefault() ?? "",
                    RolesJson = JsonSerializer.Serialize(p.Roles),
                    Status = p.Status,
                    PresenceMode = p.Presence,
                    BannerColor = Banners[p.Gradient % Banners.Length],
                    CreatedAt = clock.Day(60 - i * 3, 10, 0),
                };
                users[p.Key] = u;
                db.Users.Add(u);
            }
            await db.SaveChangesAsync();
            User U(string key) => users[key];

            // ----- Организация -----
            var org = new Organization
            {
                Name = OrgName,
                InviteCode = code,
                Color = "#7c5cff",
                OwnerId = U("sokolova").Id,
                Description = "Цифровое агентство: сайты, мобильные приложения и брендинг. Демо-компания — все люди и данные выдуманы.",
                JoinMode = "request",
                DefaultRole = "Сотрудник",
                CreatedAt = clock.Day(60, 9, 30),
            };
            db.Organizations.Add(org);
            await db.SaveChangesAsync();

            // ----- Роли -----
            var sort = 0;
            foreach (var key in new[] { "head", "pm", "accountant", "hr", "employee" })
            {
                var t = OrgMembership.RoleTemplates.First(r => r.Key == key);
                db.OrgRoles.Add(new OrgRole
                {
                    Name = t.Name, Badge = t.Badge, Color = t.Color, Description = t.About,
                    PermissionsJson = JsonSerializer.Serialize(t.Permissions), SortOrder = sort++, OrganizationId = org.Id,
                });
                if (key == "pm")
                {
                    db.OrgRoles.Add(new OrgRole
                    {
                        Name = "Разработчик", Badge = "DEV", Color = "#00bcf2", SortOrder = sort++, OrganizationId = org.Id,
                        Description = "Пишет код: каналы, файлы и свои задачи",
                        PermissionsJson = JsonSerializer.Serialize(new[] { "Читать каналы", "Писать в каналах", "Загружать файлы", "Закреплять посты", "Создавать каналы" }),
                    });
                    db.OrgRoles.Add(new OrgRole
                    {
                        Name = "Дизайнер", Badge = "DSGN", Color = "#e24d8b", SortOrder = sort++, OrganizationId = org.Id,
                        Description = "Макеты, брендинг и иллюстрации",
                        PermissionsJson = JsonSerializer.Serialize(new[] { "Читать каналы", "Писать в каналах", "Загружать файлы", "Закреплять посты" }),
                    });
                }
            }

            // ----- Отделы -----
            OrgDepartment Dept(string name, string about, string color, string? head, OrgDepartment? parent, int order)
            {
                var d = new OrgDepartment
                {
                    OrganizationId = org.Id, Name = name, Description = about, Color = color,
                    HeadId = head == null ? null : U(head).Id, ParentId = parent?.Id, SortOrder = order, CreatedById = U("sokolova").Id,
                    CreatedAt = clock.Day(55, 11, order),
                };
                db.OrgDepartments.Add(d);
                return d;
            }
            var dBoard = Dept("Руководство", "Стратегия, клиенты и бюджет компании", "#e76624", "sokolova", null, 0);
            await db.SaveChangesAsync();
            var dDev = Dept("Разработка", "Сайты, мобильные приложения и инфраструктура", "#338ced", "orlov", dBoard, 1);
            var dDesign = Dept("Дизайн", "Интерфейсы, брендинг и иллюстрации", "#e24d8b", "novikova", dBoard, 2);
            var dSales = Dept("Продажи и маркетинг", "Новые клиенты, реклама и соцсети", "#d28e05", "pavlov", dBoard, 3);
            var dFin = Dept("Финансы и HR", "Касса, зарплаты, найм и адаптация", "#00a888", "fedorova", dBoard, 4);
            await db.SaveChangesAsync();
            var dFront = Dept("Frontend", "Веб-интерфейсы и мобильная вёрстка", "#00bcf2", "lebedev", dDev, 0);
            var dBack = Dept("Backend", "API, базы данных и серверы", "#9887ef", "morozova", dDev, 1);
            await db.SaveChangesAsync();

            var deptOf = new Dictionary<string, OrgDepartment>
            {
                ["sokolova"] = dBoard, ["orlov"] = dDev, ["belova"] = dDev, ["lebedev"] = dFront, ["morozova"] = dBack,
                ["kozlov"] = dBack, ["gusev"] = dFront, ["novikova"] = dDesign, ["volkov"] = dDesign,
                ["pavlov"] = dSales, ["smirnova"] = dSales, ["fedorova"] = dFin, ["zaitseva"] = dFin,
            };
            foreach (var p in People)
            {
                var u = U(p.Key);
                u.DepartmentId = deptOf.GetValueOrDefault(p.Key)?.Id;
                db.OrgMembers.Add(new OrgMember
                {
                    UserId = u.Id, OrganizationId = org.Id, IsAdmin = u.IsAdmin, Role = u.Role, RolesJson = u.RolesJson,
                    DepartmentId = u.DepartmentId, JoinedAt = u.CreatedAt, OpenedAt = u.CreatedAt,
                });
            }
            await db.SaveChangesAsync();

            // ----- Каналы и переписка -----
            Channel Chan(string name, string cat, string about, int order, string type = "text", string[]? onlyRoles = null)
            {
                var c = new Channel
                {
                    Name = name, Category = cat, Description = about, SortOrder = order, Type = type, OrganizationId = org.Id,
                    IsPrivate = onlyRoles != null, AllowedRolesJson = JsonSerializer.Serialize(onlyRoles ?? Array.Empty<string>()),
                    CreatedAt = clock.Day(60, 9, 31 + order),
                };
                db.Channels.Add(c);
                return c;
            }
            var cGeneral = Chan("общий", "Общее", "Общий чат команды", 1);
            var cNews = Chan("объявления", "Общее", "Важные новости компании", 2, "announce");
            var cDev = Chan("разработка", "Работа", "Код, релизы и баги", 3);
            var cDesign = Chan("дизайн", "Работа", "Макеты и ревью дизайна", 4);
            var cSales = Chan("продажи", "Работа", "Лиды, клиенты и договоры", 5);
            var cOff = Chan("оффтоп", "Общее", "Обо всём, кроме работы", 6);
            var cBoard = Chan("руководство", "Работа", "Закрытый канал руководителей", 7, onlyRoles: new[] { "Руководитель" });
            await db.SaveChangesAsync();

            void Say(Channel c, string who, DateTime at, string text, bool pin = false) =>
                db.ChatMessages.Add(new ChatMessage { ChannelId = c.Id, UserId = U(who).Id, CreatedAt = at, Text = text, IsPinned = pin });

            Say(cNews, "sokolova", clock.Day(14, 10, 5), "Коллеги, всем привет! 🎉 Мы подписали договор с сетью кофеен «Северный зерновой» — делаем им сайт и мобильное приложение с бонусной картой. Старт работ — в понедельник, менеджер проекта — Мария.", pin: true);
            Say(cNews, "zaitseva", clock.Day(7, 12, 0), "Корпоратив 26 декабря в 19:00 🎄 Место — лофт на Садовой. Отметьтесь, пожалуйста, в форме до пятницы, кто будет с +1.");
            Say(cNews, "sokolova", clock.Day(2, 9, 40), "С 30 декабря по 8 января офис закрыт. Дежурный по продакшену — Павел, телефон в профиле. Всем отличных праздников заранее!", pin: true);

            Say(cGeneral, "sokolova", clock.Day(3, 9, 12), "Доброе утро! Напоминаю: в 11:00 общий созвон по итогам месяца.");
            Say(cGeneral, "belova", clock.Day(3, 9, 15), "Доброе! Подготовлю статус по «Северному» и по сайту для «ГорТранса».");
            Say(cGeneral, "pavlov", clock.Day(3, 9, 21), "У меня хорошие новости по продажам, расскажу на созвоне 😉");
            Say(cGeneral, "gusev", clock.Day(3, 9, 30), "А ссылка на созвон где?");
            Say(cGeneral, "belova", clock.Day(3, 9, 31), "Тимур, в календаре и в закрепе #объявления");
            Say(cGeneral, "smirnova", clock.Day(1, 13, 5), "Кто идёт обедать в «Лапшичную»? Выходим в 13:30");
            Say(cGeneral, "volkov", clock.Day(1, 13, 6), "Я!");
            Say(cGeneral, "lebedev", clock.Day(1, 13, 8), "+1, только доделаю ревью");
            Say(cGeneral, "fedorova", clock.Day(1, 16, 40), "Напоминаю: акты и чеки за декабрь сдаём до 25-го, пожалуйста 🙏");
            Say(cGeneral, "orlov", clock.Ago(95), "Релиз сайта «ГорТранса» выкатили, всё зелёное. Спасибо всем!");
            Say(cGeneral, "sokolova", clock.Ago(90), "Отличная работа, команда! 👏");
            Say(cGeneral, "novikova", clock.Ago(84), "Ура! Скриншоты для портфолио сделаю завтра");

            Say(cDev, "orlov", clock.Day(4, 10, 2), "Правило на декабрь: в пятницу после 16:00 в прод не катим.", pin: true);
            Say(cDev, "morozova", clock.Day(2, 11, 20), "API бонусных карт готово на стенде: начисление, списание и история. Документация в репозитории.");
            Say(cDev, "lebedev", clock.Day(2, 11, 34), "Супер, подключаю экран баланса. Ответ /balance можно отдавать сразу с уровнем карты?");
            Say(cDev, "morozova", clock.Day(2, 11, 41), "Добавила поле tier, перезалила.");
            Say(cDev, "kozlov", clock.Day(1, 10, 15), "Ночью был всплеск ошибок 502 на «ГорТрансе» — упёрлись в лимит соединений к базе. Поднял пул, мониторю.");
            Say(cDev, "orlov", clock.Day(1, 10, 22), "Павел, заведи задачу на постмортем и алерт на число соединений.");
            Say(cDev, "gusev", clock.Ago(180), "Сделал вёрстку карточки кофейни, можно ревью? PR #142");
            Say(cDev, "lebedev", clock.Ago(150), "Посмотрел, пара комментариев по адаптиву, в остальном 🔥");
            Say(cDev, "orlov", clock.Ago(40), "Код-фриз по приложению «Северного» — 24 декабря. Всё, что не успеваем, переносим на январь.");

            Say(cDesign, "novikova", clock.Day(5, 15, 0), "Финальная палитра для «Северного»: тёплый кофейный, кремовый и акцентный зелёный. Гайд в Figma.", pin: true);
            Say(cDesign, "volkov", clock.Day(2, 14, 10), "Выложил макеты онбординга приложения, 4 экрана. Жду комментарии до завтра.");
            Say(cDesign, "belova", clock.Day(2, 14, 45), "Клиенту понравился вариант с иллюстрациями, едем с ним.");
            Say(cDesign, "novikova", clock.Ago(240), "Никита, на экране оплаты увеличь кнопку и контраст текста — не проходит по доступности.");
            Say(cDesign, "volkov", clock.Ago(200), "Поправил, перезалил ✅");

            Say(cSales, "pavlov", clock.Day(6, 12, 30), "Воронка на декабрь: 12 лидов, 5 встреч, 2 КП на согласовании.", pin: true);
            Say(cSales, "smirnova", clock.Day(3, 17, 0), "Запустили рекламу кейса «ГорТранса» — за два дня 9 заявок с сайта.");
            Say(cSales, "pavlov", clock.Day(1, 11, 50), "Студия йоги «Лотос» согласовала КП на лендинг 🎉 Счёт выставляем сегодня.");
            Say(cSales, "fedorova", clock.Day(1, 12, 5), "Выставила счёт, отправила на почту клиента.");

            Say(cOff, "smirnova", clock.Day(4, 18, 10), "Кто смотрел новый сезон «Тёмной гавани»? Без спойлеров только 😅");
            Say(cOff, "kozlov", clock.Day(4, 18, 20), "Досмотрел вчера, финал огонь");
            Say(cOff, "gusev", clock.Day(2, 19, 0), "Нашёл кота возле офиса, кто-нибудь хочет забрать? 🐈");
            Say(cOff, "zaitseva", clock.Day(2, 19, 4), "Тимур, покажи фото! Возможно, заберу");

            Say(cBoard, "sokolova", clock.Day(2, 18, 0), "Бюджет на январь: заложим найм ещё одного backend-разработчика и курс по доступности для дизайнеров.");
            Say(cBoard, "orlov", clock.Day(2, 18, 12), "Поддерживаю. Без второго бэкенда весной не вытянем два приложения параллельно.");
            Say(cBoard, "pavlov", clock.Day(2, 18, 30), "Плюс по продажам Q1 ориентируемся на 3 новых клиента в месяц.");

            // ----- Проекты и задачи -----
            var pCoffee = new OrgProject { OrganizationId = org.Id, Name = "Северный зерновой", Description = "Сайт и мобильное приложение с бонусной картой для сети кофеен", Color = "#d28e05", CreatedById = U("belova").Id, CreatedAt = clock.Day(14, 11, 0) };
            var pTrans = new OrgProject { OrganizationId = org.Id, Name = "Сайт «ГорТранс»", Description = "Корпоративный сайт транспортной компании", Color = "#338ced", CreatedById = U("belova").Id, CreatedAt = clock.Day(40, 11, 0) };
            var pBrand = new OrgProject { OrganizationId = org.Id, Name = "Ребрендинг агентства", Description = "Новый логотип, сайт и портфолио «Пикселя»", Color = "#e24d8b", CreatedById = U("sokolova").Id, CreatedAt = clock.Day(20, 11, 0) };
            db.OrgProjects.AddRange(pCoffee, pTrans, pBrand);
            await db.SaveChangesAsync();

            var order = 0.0;
            void AddTask(OrgProject? p, string title, string status, string prio, string? who, string by, int? dueIn,
                string about = "", (string T, bool D)[]? check = null, int createdAgo = 7)
            {
                var created = clock.Day(createdAgo, 10, 0);
                var t = new OrgTask
                {
                    OrganizationId = org.Id, ProjectId = p?.Id, Title = title, Description = about, Status = status, Priority = prio,
                    AssigneeId = who == null ? null : U(who).Id, CreatedById = U(by).Id,
                    DueAt = dueIn == null ? null : clock.Today.AddDays(dueIn.Value),
                    ChecklistJson = JsonSerializer.Serialize((check ?? Array.Empty<(string, bool)>()).Select(c => new { t = c.T, d = c.D })),
                    SortOrder = order += 10, CreatedAt = created, UpdatedAt = created,
                    CompletedAt = status == "done" ? clock.Day(Math.Max(0, createdAgo - 3), 17, 0) : null,
                };
                if (status == "done") t.UpdatedAt = t.CompletedAt!.Value;
                db.OrgTasks.Add(t);
            }

            AddTask(pCoffee, "API бонусных карт", "done", "high", "morozova", "orlov", -2, "Начисление, списание, история операций", new[] { ("Начисление баллов", true), ("Списание", true), ("История", true), ("Документация", true) }, 12);
            AddTask(pCoffee, "Экран баланса и уровня карты", "doing", "high", "lebedev", "belova", 3, "Показывать баллы, уровень и прогресс до следующего", new[] { ("Вёрстка", true), ("Подключить /balance", true), ("Анимация прогресса", false) }, 6);
            AddTask(pCoffee, "Карточка кофейни с картой и часами работы", "review", "normal", "gusev", "lebedev", 2, "PR #142", null, 5);
            AddTask(pCoffee, "Онбординг приложения — 4 экрана", "review", "normal", "volkov", "novikova", 1, "", new[] { ("Макеты", true), ("Иллюстрации", true), ("Ревью арт-директора", false) }, 6);
            AddTask(pCoffee, "Оплата заказа через СБП", "todo", "urgent", "kozlov", "orlov", 5, "Интеграция с платёжным шлюзом, тестовый режим", new[] { ("Договор с эквайрингом", true), ("Тестовые платежи", false), ("Возвраты", false) }, 4);
            AddTask(pCoffee, "Push-уведомления о начислении баллов", "todo", "normal", "morozova", "belova", 9, "", null, 3);
            AddTask(pCoffee, "Тест-план релиза 1.0", "todo", "high", "belova", "orlov", 6, "", null, 2);
            AddTask(pTrans, "Постмортем по ошибкам 502", "doing", "urgent", "kozlov", "orlov", 0, "Разобрать ночной инцидент и добавить алерт на число соединений к базе", new[] { ("Таймлайн инцидента", true), ("Причина", true), ("Алерт в мониторинге", false) }, 1);
            AddTask(pTrans, "Релиз сайта на прод", "done", "high", "orlov", "belova", -1, "", new[] { ("Код-фриз", true), ("Регресс", true), ("Выкладка", true) }, 10);
            AddTask(pTrans, "Скриншоты кейса для портфолио", "todo", "low", "novikova", "smirnova", 4, "", null, 1);
            AddTask(pTrans, "Расписание рейсов: фильтр по остановке", "done", "normal", "lebedev", "belova", -6, "", null, 15);
            AddTask(pBrand, "Новый логотип — 3 концепции", "done", "normal", "novikova", "sokolova", -4, "", new[] { ("Мудборд", true), ("Эскизы", true), ("Презентация", true) }, 18);
            AddTask(pBrand, "Страница «Кейсы» на новом сайте", "doing", "normal", "volkov", "novikova", 10, "", null, 8);
            AddTask(pBrand, "Пост в соцсети о запуске ребрендинга", "todo", "low", "smirnova", "pavlov", 14, "", null, 3);
            AddTask(null, "Собрать акты и чеки за декабрь", "doing", "high", "fedorova", "sokolova", 7, "", new[] { ("Подрядчики", true), ("Аренда", true), ("Сервисы", false) }, 5);
            AddTask(null, "Вакансия backend-разработчика", "todo", "normal", "zaitseva", "orlov", 12, "Описание, зарплатная вилка, публикация на площадках", null, 2);
            AddTask(null, "Подготовить корпоратив 26 декабря", "doing", "normal", "zaitseva", "sokolova", 8, "", new[] { ("Площадка", true), ("Меню", true), ("Подарки", false) }, 9);
            AddTask(null, "КП для студии йоги «Лотос»", "done", "high", "pavlov", "sokolova", -1, "", null, 6);
            AddTask(null, "Бюджет и план найма на 2027 год", "doing", "high", "sokolova", "sokolova", 5, "Согласовать с руководителями отделов", new[] { ("Разработка", true), ("Дизайн", true), ("Продажи", false), ("Финансы", false) }, 4);
            AddTask(null, "Встреча с «Северным зерновым» по итогам спринта", "todo", "normal", "sokolova", "belova", 2, "", null, 1);
            AddTask(null, "Онбординг стажёра", "doing", "low", "gusev", "zaitseva", 4, "", new[] { ("Доступы", true), ("Наставник", true), ("Первая задача", true), ("Итоговая встреча", false) }, 14);

            // ----- Касса -----
            void Money(string who, decimal amount, string cat, string comment, int daysAgo) =>
                db.OrgTransactions.Add(new OrgTransaction
                {
                    OrganizationId = org.Id, UserId = U(who).Id, Amount = amount, Category = cat, Comment = comment,
                    Currency = "RUB", CreatedAt = clock.Day(daysAgo, 12, (daysAgo * 7) % 60),
                });

            for (var m = 0; m < 3; m++)
            {
                var o = m * 30;
                Money("fedorova", -1_150_000m, "зарплата", "Зарплата команды", 5 + o);
                Money("fedorova", -180_000m, "аренда", "Аренда офиса", 8 + o);
                Money("fedorova", -42_000m, "другое", "Сервисы: хостинг, Figma, почта", 10 + o);
                Money("fedorova", -95_000m, "налоги", "Налоги и взносы", 18 + o);
            }
            Money("sokolova", 2_000_000m, "взносы", "Остаток на счёте на начало квартала", 88);
            Money("pavlov", 850_000m, "продажи", "Интернет-магазин «Чайная лавка» — финал", 25);
            Money("pavlov", 390_000m, "продажи", "Лендинг для автосалона «Мотор»", 52);
            Money("pavlov", 900_000m, "продажи", "«Северный зерновой» — предоплата 50%", 13);
            Money("pavlov", 620_000m, "продажи", "«ГорТранс» — финальный этап", 3);
            Money("pavlov", 480_000m, "продажи", "«ГорТранс» — второй этап", 33);
            Money("pavlov", 350_000m, "продажи", "Интернет-магазин «Чайная лавка»", 45);
            Money("pavlov", 260_000m, "продажи", "Поддержка сайтов, 4 клиента", 62);
            Money("pavlov", 240_000m, "продажи", "Поддержка сайтов, 4 клиента", 31);
            Money("pavlov", 250_000m, "продажи", "Поддержка сайтов, 4 клиента", 1);
            Money("pavlov", 540_000m, "продажи", "Мобильное приложение «ФитПлюс»", 70);
            Money("pavlov", 180_000m, "продажи", "Студия йоги «Лотос» — лендинг", 0);
            Money("smirnova", -60_000m, "маркетинг", "Реклама кейса «ГорТранса»", 4);
            Money("smirnova", -35_000m, "маркетинг", "Таргетированная реклама", 36);
            Money("zaitseva", -45_000m, "другое", "Корпоратив — предоплата площадки", 6);
            Money("orlov", -128_000m, "закупки", "Ноутбук для нового разработчика", 20);
            Money("fedorova", -12_000m, "транспорт", "Такси на встречи с клиентами", 9);

            // Личные финансы владельца — для дашборда.
            void Mine(decimal amount, string cat, string comment, int daysAgo) =>
                db.Transactions.Add(new Transaction { UserId = U("sokolova").Id, Amount = amount, Category = cat, Comment = comment, Currency = "USD", CreatedAt = clock.Day(daysAgo, 19, daysAgo % 60) });
            Mine(4_200m, "зарплата", "Зарплата", 35); Mine(4_200m, "зарплата", "Зарплата", 5);
            Mine(-1_100m, "жильё", "Аренда квартиры", 33); Mine(-1_100m, "жильё", "Аренда квартиры", 3);
            Mine(-86.4m, "питание", "Продукты", 12); Mine(-64.9m, "питание", "Продукты", 4); Mine(-23.5m, "питание", "Кофе с командой", 1);
            Mine(-45m, "транспорт", "Такси", 9); Mine(-120m, "развлечения", "Билеты в театр", 7); Mine(-210m, "покупки", "Подарки к Новому году", 2);
            Mine(-60m, "здоровье", "Абонемент в бассейн", 15);

            db.Logs.Add(new Log { Action = "CREATE_ORG", Details = $"org=\"{OrgName}\" code=\"{code}\" demo", UserId = U("sokolova").Id });
            await db.SaveChangesAsync();
            return (org, password);
        }

        /// <summary>Удаляет демо-организацию и все демо-аккаунты со всем, что они успели создать.</summary>
        public static async Task<int> DeleteAsync(AppDbContext db)
        {
            var org = await FindAsync(db);
            if (org != null) await OrgDeletion.DeleteAsync(db, org);

            var ids = await db.Users.Where(u => u.Login.StartsWith(LoginPrefix) && u.Email.EndsWith("@pixel-demo.example.com"))
                .Select(u => u.Id).ToListAsync();
            if (ids.Count == 0) return 0;

            await db.MessageReactions.Where(r => ids.Contains(r.UserId) ||
                db.ChatMessages.Any(m => m.Id == r.MessageId && ids.Contains(m.UserId))).ExecuteDeleteAsync();
            await db.Notifications.Where(n => ids.Contains(n.UserId)).ExecuteDeleteAsync();
            await db.ChatMessages.Where(m => ids.Contains(m.UserId)).ExecuteDeleteAsync();
            await db.StoredFiles.Where(f => ids.Contains(f.UserId)).ExecuteDeleteAsync();
            await db.Transactions.Where(t => ids.Contains(t.UserId)).ExecuteDeleteAsync();
            await db.OrgTransactions.Where(t => ids.Contains(t.UserId)).ExecuteDeleteAsync();
            await db.OrgJoinRequests.Where(r => ids.Contains(r.UserId)).ExecuteDeleteAsync();
            await db.FormResponses.Where(r => ids.Contains(r.UserId)).ExecuteDeleteAsync();
            await db.UserNotes.Where(n => ids.Contains(n.UserId)).ExecuteDeleteAsync();
            await db.SupportMessages.Where(m => ids.Contains(m.UserId)).ExecuteDeleteAsync();
            await db.SupportTickets.Where(t => ids.Contains(t.UserId)).ExecuteDeleteAsync();
            await db.Payments.Where(p => ids.Contains(p.UserId)).ExecuteDeleteAsync();
            await db.OrgTasks.Where(t => t.AssigneeId != null && ids.Contains(t.AssigneeId.Value)).ExecuteUpdateAsync(s => s.SetProperty(t => t.AssigneeId, (int?)null));
            await db.Logs.Where(l => l.UserId != null && ids.Contains(l.UserId.Value)).ExecuteUpdateAsync(s => s.SetProperty(l => l.UserId, (int?)null));
            await db.OrgMembers.Where(m => ids.Contains(m.UserId)).ExecuteDeleteAsync();
            await db.Users.Where(u => ids.Contains(u.Id)).ExecuteDeleteAsync();
            return ids.Count;
        }

        /// <summary>Время «по Москве» в рабочие часы, переведённое во время сервера, и не позже текущего момента.</summary>
        private sealed class Clock
        {
            private static readonly TimeSpan Msk = TimeSpan.FromHours(3);
            private readonly DateTime _nowUtc = DateTime.UtcNow;
            public DateTime Today => DateTime.Now.Date;

            public DateTime Day(int daysAgo, int hour, int minute)
            {
                var mskDate = (_nowUtc + Msk).Date.AddDays(-daysAgo);
                var utc = DateTime.SpecifyKind(mskDate.AddHours(hour).AddMinutes(minute) - Msk, DateTimeKind.Utc);
                if (utc > _nowUtc) utc = _nowUtc.AddMinutes(-(daysAgo + 1) * 30 - minute);
                return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local);
            }

            public DateTime Ago(int minutes) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(_nowUtc.AddMinutes(-minutes), DateTimeKind.Utc), TimeZoneInfo.Local);
        }
    }
}
