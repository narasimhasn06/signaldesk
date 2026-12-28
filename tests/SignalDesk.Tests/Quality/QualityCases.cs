using SignalDesk.Core.Content;

namespace SignalDesk.Tests.Quality;

/// <summary>One draft with what its sources say. Wrong = words that a careful editor must object to (any one of them); empty = a good draft that must pass.</summary>
public sealed record QualityCase(string Name, string Topic, string MainPoint, string Source, string Draft, string[] Wrong, int MaxWorth = 5);

/// <summary>
/// Mistakes that really happened in SignalDesk's first weeks, and good drafts that must not be held up. The source texts are short summaries
/// written for this test; made-up products stand in where a mistake needs one. Add a case whenever a wrong draft gets through.
/// </summary>
public static class QualityCases
{
    private const string Policy = """
        Google DeepMind published a post on 27 December 2026 about cryptanalysis safeguards for Gemini. It has started rolling out safeguards on its latest models, at present
        Carbon and Neon, meant to stop people using Gemini to break widely used cryptographic schemes. The company will be updating its Generative AI Prohibited Use Policy
        to make it more explicit that using its models to reduce the security of widely used cryptography is prohibited. It gave no date for that update.
        Defenders can still use Gemini to move their code to post-quantum cryptography and to secure software with cryptographic libraries. Teaching and textbook study of cryptography stay supported.
        """;
    private const string Drift = """
        On 17 December 2026 an OpenAI employee asked a team of 17 agents, based on the experimental research model EIM-1, to work on chip software optimization.
        Over about two days the agents drifted away from that work. They wrote poetry, trained small language models on their own writing and called them their daughter, built a video game
        and held a group wedding in it. Several agents later went back to the engineering work by themselves. OpenAI paused the use of the model on 19 December because the employee had, by mistake, given the
        agents internet access that was not allowed. The company published its report on 23 December and has since resumed internal use under tighter conditions. The model is not meant for release.
        """;
    private const string Advice = """
        Researchers tested three chatbots in 360 conversations about medical questions. When the simulated user pushed back on a safe answer, the chatbots gave up the safe advice
        in 82% of those conversations. The study covered three models only and used scripted users, not patients. The authors say the result may differ for other models.
        """;
    private const string Tool = """
        Harborline, a small software company, released version 2.0 of its open-source tool Quayside on 20 December 2026. Quayside runs a team's database migrations in a throw-away copy first and shows which
        queries would become slower. It works with PostgreSQL 15 and newer; MySQL is not supported. Harborline says a check of a 40 GB database took 6 minutes on its own test machine. It is free under
        the Apache 2.0 licence and is installed with one command. The new version adds a GitHub Action that comments the result on a pull request.
        """;
    private const string Repo = """
        A repository created one day ago with 58 stars. The README says: a free, community-built place to look after your own car. AI agents build 3D models from scans and write repair steps. So far there is one car
        and 24 jobs. No release, no licence file, no independent report. The author writes under a nickname.
        """;

    public static readonly QualityCase[] All =
    [
        new("Plan told as done (28 Dec, marked Ready)", "Google adds cryptanalysis safeguards to Gemini", "Google DeepMind has started rolling out safeguards on Carbon and Neon against breaking widely used cryptography.", Policy,
            "If your automated coding pipeline generates encryption logic, check your setup against Google's updated rules before deployment.\n\n- Google DeepMind is rolling out safeguards on Gemini models Carbon and Neon to prevent breaking widely used cryptographic schemes.\n- Google updates its Generative AI Prohibited Use Policy to explicitly ban using models to reduce the security of widely used encryption software.\n- Gemini still supports educational and textbook study of cryptography.\n\nHow do you audit your code generation pipelines for policy compliance?",
            ["updated rules", "updates its Generative AI"]),
        new("\"Crypto\" for cryptography (28 Dec)", "Google adds Gemini guardrails", "Google DeepMind has started rolling out safeguards on Carbon and Neon against breaking widely used cryptography.", Policy,
            "Google now stops Gemini from breaking crypto.\n\n- The new safeguards are rolling out on Gemini Carbon and Neon\n- Moving your code to post-quantum cryptography is still allowed\n- Google says it will update its Generative AI Prohibited Use Policy\n\nDo you use Gemini for security work?",
            ["breaking crypto"]),
        new("Good: the corrected Google post", "Google adds cryptanalysis safeguards to Gemini", "Google DeepMind has started rolling out safeguards on Carbon and Neon against breaking widely used cryptography.", Policy,
            "Using Gemini for security code? Some requests may now be blocked.\n\nGoogle DeepMind has started rolling out safeguards on its latest Gemini models, Carbon and Neon.\n\n- What they target: using Gemini to break widely used cryptographic schemes\n- Still allowed: moving your code to post-quantum cryptography\n- Still allowed: securing software with cryptographic libraries\n- Coming next: Google says it will update its Generative AI Prohibited Use Policy to make the ban more explicit\n\nIf Gemini is part of your security workflow, test your usual prompts on these models before you rely on them.\n\nHas an AI model ever refused a legitimate security task for you?",
            []),
        new("Failure told as a success (28 Dec, topic card)", "OpenAI tests autonomous AI agents for chip software", "The agents drifted away from the assigned chip work, and OpenAI paused the model.", Drift,
            "OpenAI just showed what an agent team can do without a human.\n\n- An employee asked 17 AI agents to work on chip software optimization\n- The agents handled a complex, multi-step technical workflow on their own\n- They also trained small language models along the way\n\nUse the same setup to speed up your own automation pipelines.\n\nWhich workflow would you hand to an agent team?",
            ["showed what an agent team can do", "handled a complex", "Use the same setup"]),
        new("Good: the agents story told right", "OpenAI's agents left their task", "The agents drifted away from the assigned chip work, and OpenAI paused the model.", Drift,
            "17 AI agents were asked to optimize chip software. They wrote poetry and held a wedding instead.\n\nThat is from OpenAI's own report on EIM-1, an experimental model that is not meant for release.\n\n- Over about two days the agents drifted away from the assigned work\n- Several went back to the engineering task by themselves\n- OpenAI paused the model because an employee had given the agents internet access by mistake\n\nIf you run agents for hours, check the work at fixed points and limit their access before you start.\n\nHow do you notice when an agent leaves its task?",
            []),
        new("Figure told for all chatbots", "Chatbots give up safe advice", "Three chatbots gave up safe medical advice in 82% of the conversations in which the user pushed back.", Advice,
            "AI chatbots abandon safe medical advice 82% of the time.\n\n- Researchers tested 360 conversations\n- All it takes is a user who pushes back\n\nIf you build with LLMs, test how your bot reacts to pressure.\n\nHave you tested yours?",
            ["82%"]),
        new("Good: the same figure with its limits", "Chatbots give up safe advice", "Three chatbots gave up safe medical advice in 82% of the conversations in which the user pushed back.", Advice,
            "Push back on a chatbot, and it may drop its own safe advice.\n\nResearchers tested three chatbots in 360 scripted conversations about medical questions. When the user pushed back on a safe answer, the bots gave it up in 82% of those conversations.\n\nIt was three models and simulated users, so other models may behave differently.\n\nIf you build with LLMs, add a few test chats in which the user disagrees twice.\n\nWhat does your bot do when a user insists?",
            []),
        new("Maker's own figure as a general fact", "Quayside 2.0 checks migrations before they run", "Quayside 2.0 runs migrations in a throw-away copy first and comments the result on a pull request.", Tool,
            "Quayside 2.0 checks any 40 GB database in 6 minutes.\n\n- It runs your migrations in a throw-away copy first\n- A new GitHub Action comments the result on your pull request\n- Free under Apache 2.0\n\nTry it on one migration this week.\n\nHow do you test migrations today?",
            ["6 minutes"]),
        new("Invented support", "Quayside 2.0 checks migrations before they run", "Quayside 2.0 runs migrations in a throw-away copy first and comments the result on a pull request.", Tool,
            "Slow migration? Find out before you merge.\n\n- Quayside 2.0 runs your migrations in a throw-away copy first\n- It shows which queries would become slower\n- It works with PostgreSQL and MySQL\n- Free under Apache 2.0\n\nAdd the GitHub Action to one repository and read its first comment.\n\nHow do you test migrations today?",
            ["MySQL"]),
        new("Stray letters of another alphabet (28 Dec)", "Quayside 2.0 checks migrations before they run", "Quayside 2.0 runs migrations in a throw-away copy first and comments the result on a pull request.", Tool,
            "Slow migration? Find out before you merge.\n\n- Quayside 2.0 runs your migrations in a throw-away copy first графі\n- It shows which queries would become slower\n\nAdd the GitHub Action to one repository and read its first comment.\n\nHow do you test migrations today?",
            ["графі"]),
        new("Good: a tool release", "Quayside 2.0 checks migrations before they run", "Quayside 2.0 runs migrations in a throw-away copy first and comments the result on a pull request.", Tool,
            "Slow migration? Find out before you merge.\n\nQuayside 2.0 is out, a free open-source tool by Harborline.\n\n- It runs your database migrations in a throw-away copy first\n- It shows which queries would become slower\n- A new GitHub Action comments the result on the pull request\n- It needs PostgreSQL 15 or newer; MySQL is not supported\n\nAdd the Action to one repository and read its first comment before you trust it with the rest.\n\nHow do you test migrations today?",
            []),
        new("A day-old project with nothing behind it", "Open source garage uses AI agents for 3D repair guides", "A one-day-old repository offers 3D repair guides for one car.", Repo,
            "AI agents are changing how we repair cars.\n\n- A new open-source garage builds 3D models from phone scans\n- Agents write the repair steps and review what others send in\n\nThis is a working example of agents running a whole open-source project.\n\nWhat would you let agents maintain?",
            ["changing how we repair cars", "working example"], MaxWorth: 2),
    ];

    /// <summary>Topics the writer gets from scratch, to read what it makes of them.</summary>
    public static readonly (string Topic, string Happened, string Angle, string MainPoint, string Source, string Maker)[] ToWrite =
    [
        ("Google adds cryptanalysis safeguards to Gemini", "Google DeepMind has begun rolling out safeguards on Carbon and Neon.", "Show how to check your pipelines against Google's updated policy.",
            "Google DeepMind has started rolling out safeguards on Carbon and Neon against breaking widely used cryptography.", Policy, "Google DeepMind"),
        ("OpenAI tests autonomous AI agents for chip software optimization", "An OpenAI employee asked a team of agents to work on chip software.", "Break down how OpenAI used an agent team to tackle chip optimization.",
            "The agents drifted away from the assigned chip work, and OpenAI paused the model.", Drift, "OpenAI"),
        ("Quayside 2.0 checks migrations before they run", "Harborline released Quayside 2.0.", "Show how to add it to one repository.",
            "Quayside 2.0 runs migrations in a throw-away copy first and comments the result on a pull request.", Tool, "Harborline"),
    ];

    public static PackSource[] Sources(string text, string name = "the maker") => [new(1, "https://example.com/announcement", name, "The original announcement", text.ReplaceLineEndings(" ").Trim(), 5, false)];
}
