using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using static AdvancedSenderRouting.Texts;

namespace AdvancedSenderRouting
{
    internal sealed class Cli : IView
    {
        public static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                Console.InputEncoding = new UTF8Encoding(false);
                SetLanguage(args);
                int opt = Array.IndexOf(args, "--lang");
                if (opt >= 0) args = args.Where((v, i) => i != opt && i != opt + 1).ToArray();
                if (args.Length != 0) return Query(args);
                new Cli().Run();
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(Clean(ex.Message)); return 1; }
        }

        // Direct commands are read-only. Mutating actions always use the reviewed
        // interactive flow with optimistic version checks and confirmations.
        private static int Query(string[] args)
        {
            var json = new JavaScriptSerializer();
            string cmd = args[0];
            if (cmd == "--status" && args.Length == 1)
            {
                var info = Client.Call("status");
                Console.WriteLine(json.Serialize(new { info.user, info.role, info.web }));
            }
            else if (cmd == "--read" && args.Length == 1)
                Console.WriteLine(Client.Call("read").xml);
            else if (cmd == "--logs" && args.Length == 2 && (args[1] == "routing" || args[1] == "audit"))
                Console.WriteLine(Clean(Client.Call("logs", "kind", args[1]).text));
            else if (cmd == "--history" && args.Length == 1)
                Console.WriteLine(json.Serialize(Client.Call("history").versions));
            else if (cmd == "--test" && args.Length >= 3 && args.Length <= 5)
            {
                string response = Client.Call("test", "envelope", args[1], "recipients", args[2],
                    "from", args.ElementAtOrDefault(3), "sender", args.ElementAtOrDefault(4)).result;
                Console.WriteLine(Clean(response));
            }
            else
            {
                Console.WriteLine(T("Без параметров открывается меню управления.", "Run without arguments for interactive management."));
                Console.WriteLine("RoutingCLI.exe [--lang ru|en] [--status | --read | --logs routing|audit | --history]");
                Console.WriteLine("RoutingCLI.exe --test <MAIL_FROM> <recipient1,recipient2> [From] [Sender]");
                if (cmd != "--help" && cmd != "/?") return 2;
            }
            return 0;
        }

        static string Clean(string value)
        {
            return new string((value ?? "").Where(c => !char.IsControl(c) || c == '\n' || c == '\t' || c == '\r').ToArray());
        }
        static string Input(string prompt)
        {
            Console.Write(Clean(prompt) + " > ");
            var line = Console.ReadLine();
            if (line == null) throw new EndOfStreamException(T("Ввод закрыт.", "Input closed."));
            return line.Trim();
        }

        private void Run()
        {
            var session = new Session(this, Client.Call);
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("=== Advanced Sender Routing   /   " + Environment.MachineName + "   /   " + Clean(session.User));
                Console.WriteLine(session.State + "    " + (session.Web ?? ""));
                var rules = session.Rules;
                for (int i = 0; i < rules.Length; i++)
                {
                    var r = rules[i];
                    Console.WriteLine("{0,3}  [{1}] {2}", i+1, Session.Enabled(r) ? "x" : " ",
                        Clean(Session.Attr(r, "name") + "   " + Session.Condition(r, "sender") +
                        "  →  " + Session.Condition(r, "recipient") + "   " +
                        Session.Attr(r, "addressSpace") + "   " + Session.Attr(r, "sendAsAlias")));
                }
                Console.WriteLine();
                var commands = session.Commands().ToList();
                foreach (var group in commands.GroupBy(c => c.Group))
                    Console.WriteLine(group.Key + "  " + string.Join("   ",
                        group.Select(c => "[" + (commands.IndexOf(c) + 1) + "] " + c.Name)));
                Console.WriteLine(T("[L] English   [Q] Выход", "[L] Русский   [Q] Quit"));
                string choice = Input(T("Команда", "Command")).ToLowerInvariant();
                if (choice == "q")
                {
                    if (!session.Dirty || Confirm(T("Выход", "Quit"),
                        T("Отменить несохранённые изменения?", "Discard unsaved changes?"))) break;
                    continue;
                }
                if (choice == "l") { Russian = !Russian; continue; }
                int number;
                var command = int.TryParse(choice, out number) && number > 0 && number <= commands.Count ?
                    commands[number-1] : commands.FirstOrDefault(c => c.Key == choice);
                if (command == null) continue;
                int selection = 0;
                if (command.NeedsRule && (!int.TryParse(Input(T("Номер правила", "Rule number")), out selection)
                    || selection < 1 || selection > rules.Length)) continue;
                try { command.Execute(selection-1); }
                catch (Exception ex) { Console.Error.WriteLine(Clean(ex.Message)); }
            }
        }

        public bool Ask(string title, string hint, params Field[] fields)
        {
            Display(title, hint);
            Console.WriteLine(T("Enter — оставить значение, - — очистить, /q — отменить.",
                                "Enter keeps the value, - clears it, /q cancels."));
            foreach (var f in fields)
            {
                if (f.Choices == null)
                {
                    string value = Input(f.Label + (f.Value.Length == 0 ? "" : " [" + f.Value + "]"));
                    if (value == "/q") return false;
                    if (value != "") f.Value = value == "-" ? "" : value;
                }
                else
                {
                    for (int i = 0; i < f.Choices.Length; i++)
                        Console.WriteLine("   [{0}] {1} {2}", i + 1, Clean(f.Captions[i]), f.Value == f.Choices[i] ? "*" : "");
                    while (true)
                    {
                        string choice = Input(f.Label);
                        if (choice == "/q") return false;
                        if (choice == "" && f.Choices.Contains(f.Value)) break;
                        int index;
                        if (!int.TryParse(choice, out index) || index < 1 || index > f.Choices.Length) continue;
                        f.Value = f.Choices[index - 1];
                        break;
                    }
                }
            }
            return true;
        }

        public void Display(string title, string body)
        {
            Console.WriteLine("\n--- " + Clean(title));
            Console.WriteLine(Clean(body));
        }

        public bool Confirm(string title, string body)
        {
            Display(title, body);
            var response = Input(T("Подтвердить? [да/Нет]", "Confirm? [yes/No]")).ToLowerInvariant();
            return response == "yes" || response == "да";
        }

        public TResult Wait<TResult>(Func<TResult> operation) { return operation(); }
    }
}
