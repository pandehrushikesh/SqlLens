using Bogus;

namespace SqlLens.DevDb;

/// <summary>
/// Generates the invented test data with Bogus. A fixed seed makes the data repeatable;
/// dates are anchored on the as-of date so "last 30 days" questions always have data.
/// Everything here is fake: names, numbers, codes, texts.
/// </summary>
public sealed class Seeder(DevDatabase db, int seed, DateTime asOf)
{
    private const int PatientCount = 3000;
    private const int OrderCount = 12000;

    private readonly DateTime _start = asOf.Date.AddYears(-3);
    private readonly DateTime _asOf = asOf.Date.AddDays(1).AddSeconds(-1); // end of the as-of day
    private Faker _f = null!;

    // Reference data -----------------------------------------------------------------------------

    private static readonly (string Cd, string Desc, string Actv)[] Modalities =
    [
        ("CT", "Computed Tomography", "Y"), ("MR", "Magnetic Resonance", "Y"), ("US", "Ultrasound", "Y"),
        ("XR", "Radiography", "Y"), ("NM", "Nuclear Medicine", "Y"), ("MG", "Mammography", "Y"),
        ("FL", "Fluoroscopy", "Y"), ("PT", "PET (decommissioned)", "N")
    ];

    // Share of studies per modality.
    private static readonly string[] ModPick = ["XR", "CT", "US", "MR", "MG", "FL", "NM"];
    private static readonly float[] ModWeight = [0.35f, 0.20f, 0.15f, 0.12f, 0.08f, 0.06f, 0.04f];

    private static readonly (string Cd, string Desc)[] BodyParts =
    [
        ("HEAD", "Head"), ("NECK", "Neck"), ("CHEST", "Chest"), ("ABD", "Abdomen"), ("PELV", "Pelvis"),
        ("SPINE", "Spine"), ("SHLDR", "Shoulder"), ("KNEE", "Knee"), ("HAND", "Hand"), ("FOOT", "Foot"),
        ("BREAST", "Breast"), ("WHOLE", "Whole body")
    ];

    private static readonly (string Cd, string Desc, string Mod, string Bp, decimal Rvu)[] Procedures =
    [
        ("CT100", "CT head without contrast", "CT", "HEAD", 1.10m),
        ("CT110", "CT head with contrast", "CT", "HEAD", 1.40m),
        ("CT200", "CT chest with contrast", "CT", "CHEST", 1.60m),
        ("CT300", "CT abdomen and pelvis with contrast", "CT", "ABD", 2.10m),
        ("CT400", "CT lumbar spine without contrast", "CT", "SPINE", 1.30m),
        ("MR100", "MR brain without and with contrast", "MR", "HEAD", 2.80m),
        ("MR400", "MR lumbar spine without contrast", "MR", "SPINE", 2.20m),
        ("MR700", "MR knee without contrast", "MR", "KNEE", 1.90m),
        ("MR710", "MR shoulder without contrast", "MR", "SHLDR", 1.90m),
        ("US300", "US abdomen complete", "US", "ABD", 0.90m),
        ("US310", "US pelvis transabdominal", "US", "PELV", 0.80m),
        ("US120", "US neck soft tissue", "US", "NECK", 0.70m),
        ("XR200", "XR chest 2 views", "XR", "CHEST", 0.25m),
        ("XR400", "XR lumbar spine 3 views", "XR", "SPINE", 0.35m),
        ("XR700", "XR knee 3 views", "XR", "KNEE", 0.30m),
        ("XR800", "XR hand 3 views", "XR", "HAND", 0.25m),
        ("XR900", "XR foot 3 views", "XR", "FOOT", 0.25m),
        ("NM200", "NM lung perfusion", "NM", "CHEST", 1.20m),
        ("NM900", "NM whole body bone scan", "NM", "WHOLE", 1.50m),
        ("MG100", "Screening mammogram bilateral", "MG", "BREAST", 0.70m),
        ("MG110", "Diagnostic mammogram unilateral", "MG", "BREAST", 0.80m),
        ("FL300", "Fluoroscopic upper GI series", "FL", "ABD", 0.90m),
        ("FL310", "Fluoroscopic barium swallow", "FL", "NECK", 0.70m)
    ];

    private static readonly (string Cd, string Desc)[] Diagnoses =
    [
        ("DX101", "Headache, unspecified"), ("DX102", "Head injury"), ("DX201", "Cough, persistent"),
        ("DX202", "Shortness of breath"), ("DX203", "Follow-up of lung nodule"), ("DX301", "Abdominal pain"),
        ("DX302", "Nausea and vomiting"), ("DX401", "Low back pain"), ("DX501", "Knee pain"),
        ("DX502", "Shoulder pain"), ("DX601", "Breast screening"), ("DX602", "Breast lump"),
        ("DX701", "Fracture, suspected"), ("DX801", "Cancer staging"), ("DX802", "Cancer follow-up"),
        ("DX901", "Difficulty swallowing"), ("DX902", "Neck swelling"), ("DX999", "Other")
    ];

    private static readonly string[] SeriesNames =
        ["Localizer", "Axial", "Coronal", "Sagittal", "Post contrast", "Delayed", "Recon thin", "Scout", "Cine", "PA", "Lateral"];

    // Generated lookups kept for relationships
    private readonly List<(int Id, short Fac, string Mod, int Scanner)> _rooms = [];
    private readonly List<int> _radiologists = [];
    private float[] _radWeights = [];
    private readonly List<int> _referrers = [];
    private readonly List<(int Id, short Fac)> _techs = [];
    private readonly Dictionary<int, int?> _primaryCarrier = [];

    public async Task RunAsync()
    {
        Randomizer.Seed = new Random(seed);
        _f = new Faker("en");

        await SeedLookupsAsync();
        await SeedPeopleAsync();
        await SeedWorkflowAsync();
        await SeedAuditAsync();
    }

    private async Task SeedLookupsAsync()
    {
        await db.BulkInsertAsync("MOD_LKP", Modalities.Select(m => new object?[] { m.Cd, m.Desc, m.Actv }));
        await db.BulkInsertAsync("STAT_LKP", new object?[][]
        {
            new object?[] { "S", "Scheduled", "OPEN" }, ["A", "Arrived", "OPEN"], ["I", "In progress", "OPEN"],
            ["C", "Completed", "DONE"], ["X", "Cancelled", "CANCELLED"]
        });
        await db.BulkInsertAsync("BODY_PART_LKP", BodyParts.Select(b => new object?[] { b.Cd, b.Desc }));
        await db.BulkInsertAsync("PRIO_LKP", new object?[][]
        {
            new object?[] { "S", "Stat", 60 }, ["U", "Urgent", 240], ["R", "Routine", 1440]
        });
        await db.BulkInsertAsync("DEPT_LKP", new object?[][]
        {
            new object?[] { "RAD", "Radiology" }, ["EMER", "Emergency"], ["ORTH", "Orthopedics"], ["ONC", "Oncology"],
            ["CARD", "Cardiology"], ["IMED", "Internal Medicine"], ["NEUR", "Neurology"], ["OBGY", "Obstetrics and Gynecology"],
            ["PEDS", "Pediatrics"]
        });
        await db.BulkInsertAsync("FAC_MSTR", new object?[][]
        {
            new object?[] { (short)1, "NRTH", "Northgate Imaging Center", "Riverton", "Y" },
            [(short)2, "LKSD", "Lakeside General", "Lakeside", "Y"],
            [(short)3, "HLVW", "Hillview Clinic", "Hillview", "Y"],
            [(short)4, "OLDT", "Old Town Annex", "Riverton", "N"]
        });

        // Rooms and scanners: facilities 1-2 have everything, 3 is outpatient, 4 is a closed annex.
        var facMods = new Dictionary<short, string[]>
        {
            [1] = ["CT", "CT", "MR", "US", "XR", "XR", "NM", "MG", "FL"],
            [2] = ["CT", "MR", "MR", "US", "US", "XR", "XR", "FL"],
            [3] = ["XR", "US", "MG"],
            [4] = ["XR"]
        };
        string[] mfrs = ["Acme Medical", "Borealis Imaging", "Corvid Systems", "Delta Radiologic"];
        var roomRows = new List<object?[]>();
        var scnrRows = new List<object?[]>();
        int roomId = 0;
        foreach (var (fac, mods) in facMods)
        {
            foreach (var mod in mods)
            {
                roomId++;
                roomRows.Add([roomId, fac, $"{mod}-{roomId:D2}", mod]);
                scnrRows.Add([roomId, roomId, _f.PickRandom(mfrs), $"{mod}X-{_f.Random.Number(100, 900)}",
                    _start.AddYears(-_f.Random.Number(0, 6)).AddDays(_f.Random.Number(0, 300)), $"{mod}SCN{roomId:D2}"]);
                _rooms.Add((roomId, fac, mod, roomId));
            }
        }
        await db.BulkInsertAsync("ROOM_MSTR", roomRows);
        await db.BulkInsertAsync("SCNR_MSTR", scnrRows);

        await db.BulkInsertAsync("PROC_LKP", Procedures.Select(p => new object?[] { p.Cd, p.Desc, p.Mod, p.Bp, p.Rvu }));
        await db.BulkInsertAsync("DX_LKP", Diagnoses.Select(d => new object?[] { d.Cd, d.Desc }));
        await db.BulkInsertAsync("CNTRST_LKP", new object?[][]
        {
            new object?[] { "IOD300", "Iodinated contrast 300", "IV" }, ["IOD350", "Iodinated contrast 350", "IV"],
            ["GAD01", "Gadolinium agent", "IV"], ["BAR01", "Barium suspension", "ORAL"]
        });
        await db.BulkInsertAsync("INS_CARR_LKP", new object?[][]
        {
            new object?[] { 1, "Evergreen Health Plan", "HMO" }, [2, "Bluebird Mutual", "PPO"], [3, "Summit Care", "PPO"],
            [4, "Harbor Health Partners", "HMO"], [5, "State Medical Program", "GOVT"], [6, "Senior Care Program", "GOVT"],
            [7, "Prairie Insurance Co", "PPO"], [8, "Self-pay", "SELF"]
        });
        await db.BulkInsertAsync("CANC_RSN_LKP", new object?[][]
        {
            new object?[] { "PTNS", "Patient no-show" }, ["PTRQ", "Patient request"], ["DUPL", "Duplicate order"],
            ["INSF", "Insurance not authorized"], ["CLIN", "Clinically not indicated"]
        });
    }

    private async Task SeedPeopleAsync()
    {
        // Patients
        var pts = new List<object?[]>();
        var addr = new List<object?[]>();
        var cntct = new List<object?[]>();
        var ins = new List<object?[]>();
        int addrId = 0, insId = 0;
        for (int id = 1; id <= PatientCount; id++)
        {
            var sex = _f.Random.WeightedRandom(["F", "M", "U"], [0.52f, 0.47f, 0.01f]);
            var gender = sex == "M" ? Bogus.DataSets.Name.Gender.Male : Bogus.DataSets.Name.Gender.Female;
            var first = _f.Name.FirstName(gender);
            var last = _f.Name.LastName();
            var zip = _f.Address.ZipCode("#####");
            var created = _f.Date.Between(_start.AddYears(-2), _asOf);
            pts.Add([id, $"M{_f.Random.Number(1_000_000, 9_999_999)}", first, last,
                _f.Date.Between(new DateTime(1930, 1, 1), asOf.AddYears(-1)).Date, sex, zip[..3],
                _f.Random.Bool(0.02f) ? "Y" : "N", created, _f.Random.Bool(0.3f) ? created.AddDays(_f.Random.Number(1, 200)) : null]);

            addr.Add([++addrId, id, "H", _f.Address.StreetAddress(), _f.Address.City(), _f.Address.StateAbbr(), zip, created.Date]);
            if (_f.Random.Bool(0.1f))
                addr.Add([++addrId, id, "M", _f.Address.StreetAddress(), _f.Address.City(), _f.Address.StateAbbr(), _f.Address.ZipCode("#####"), created.Date]);

            cntct.Add([id, id, _f.Phone.PhoneNumber("###-###-####"), _f.Internet.Email(first, last),
                _f.Random.Bool(0.7f) ? _f.Name.FullName() : null, _f.Random.Bool(0.7f) ? _f.Phone.PhoneNumber("###-###-####") : null]);

            if (_f.Random.Bool(0.92f))
            {
                var carrier = _f.Random.Number(1, 7);
                _primaryCarrier[id] = carrier;
                ins.Add([++insId, id, carrier, _f.Random.Replace("??#######").ToUpperInvariant(), _f.Random.Bool(0.7f) ? $"G{_f.Random.Number(10000, 99999)}" : null,
                    "Y", created.Date, null]);
                if (_f.Random.Bool(0.15f))
                    ins.Add([++insId, id, _f.Random.Number(1, 7), _f.Random.Replace("??#######").ToUpperInvariant(), null, "N", created.Date,
                        _f.Random.Bool(0.5f) ? created.Date.AddDays(_f.Random.Number(30, 700)) : null]);
            }
            else _primaryCarrier[id] = null; // self-pay
        }
        await db.BulkInsertAsync("PT_MSTR", pts);
        await db.BulkInsertAsync("PT_ADDR", addr);
        await db.BulkInsertAsync("PT_CNTCT", cntct);
        await db.BulkInsertAsync("PT_INS", ins);

        // Physicians: 30 radiologists (some read far more than others), 90 referrers.
        var phys = new List<object?[]>();
        string[] depts = ["EMER", "ORTH", "ONC", "CARD", "IMED", "NEUR", "OBGY", "PEDS"];
        string[] radSpecialties = ["Neuroradiology", "Body imaging", "Musculoskeletal", "Breast imaging", "Nuclear medicine", "General radiology"];
        for (int id = 1; id <= 120; id++)
        {
            bool rad = id <= 30;
            bool active = _f.Random.Bool(0.95f);
            phys.Add([id, $"Dr. {_f.Name.FirstName()} {_f.Name.LastName()}", rad ? "RAD" : _f.PickRandom(depts),
                rad ? _f.PickRandom(radSpecialties) : null, rad ? "Y" : "N", active ? "Y" : "N"]);
            if (rad) _radiologists.Add(id); else _referrers.Add(id);
        }
        _radWeights = _radiologists.Select(_ => (float)Math.Pow(_f.Random.Double(0.2, 1.0), 2)).ToArray();
        await db.BulkInsertAsync("REF_PHYS", phys);

        var staff = new List<object?[]>();
        for (int id = 1; id <= 80; id++)
        {
            var role = id <= 50 ? "TECH" : id <= 65 ? "NURSE" : "CLERK";
            var fac = (short)_f.Random.WeightedRandom([1, 2, 3], [0.45f, 0.4f, 0.15f]);
            staff.Add([id, _f.Name.FullName(), role, fac, _f.Date.Between(_start.AddYears(-10), _asOf).Date]);
            if (role == "TECH") _techs.Add((id, fac));
        }
        await db.BulkInsertAsync("STAFF_MSTR", staff);

        var users = new List<object?[]>();
        int usrId = 0;
        foreach (var s in staff)
            users.Add([++usrId, s[0], null, $"u{usrId:D4}", _f.Random.Bytes(32), _f.Date.Between(_asOf.AddDays(-60), _asOf), _f.Random.Bool(0.03f) ? "Y" : "N"]);
        foreach (var p in phys)
            users.Add([++usrId, null, p[0], $"u{usrId:D4}", _f.Random.Bytes(32), _f.Date.Between(_asOf.AddDays(-60), _asOf), _f.Random.Bool(0.03f) ? "Y" : "N"]);
        await db.BulkInsertAsync("USR_ACCT", users);
        _userCount = usrId;
    }

    private int _userCount;

    private async Task SeedWorkflowAsync()
    {
        var ordHdr = new List<object?[]>();
        var ordDtl = new List<object?[]>();
        var appts = new List<object?[]>();
        var studies = new List<object?[]>();
        var series = new List<object?[]>();
        var stor = new List<object?[]>();
        var contrast = new List<object?[]>();
        var reports = new List<object?[]>();
        var reportTxt = new List<object?[]>();
        var addenda = new List<object?[]>();
        var charges = new List<object?[]>();

        int dtlId = 0, stdyId = 0, serId = 0, rptId = 0, addmId = 0, chgId = 0;
        string[] cancelReasons = ["PTNS", "PTRQ", "DUPL", "INSF", "CLIN"];
        var horizon = _asOf.AddDays(30);

        for (int ordId = 1; ordId <= OrderCount; ordId++)
        {
            int pt = _f.Random.Number(1, PatientCount);
            var prio = _f.Random.WeightedRandom(["R", "U", "S"], [0.75f, 0.17f, 0.08f]);
            var ordDt = _f.Date.Between(_start, horizon.AddDays(-14));
            var mod = _f.Random.WeightedRandom(ModPick, ModWeight);

            // Facility: one that has the modality; the closed annex only for older orders.
            var roomChoices = _rooms.Where(r => r.Mod == mod && (r.Fac != 4 || ordDt < _asOf.AddYears(-1))).ToList();
            var room = _f.PickRandom(roomChoices);
            var dx = _f.PickRandom(Diagnoses).Cd;

            int lines = _f.Random.Bool(0.85f) ? 1 : 2;
            var lineStatuses = new List<char>();
            string? cancelReason = null;

            for (int line = 1; line <= lines; line++)
            {
                var proc = _f.PickRandom(Procedures.Where(p => p.Mod == mod).ToArray());
                ordDtl.Add([++dtlId, ordId, (byte)line, proc.Cd]);

                // Study date: same day for stat, up to two weeks later for routine.
                var stdyDt = prio == "S"
                    ? ordDt.AddMinutes(_f.Random.Number(20, 180))
                    : ordDt.Date.AddDays(_f.Random.Number(prio == "U" ? 0 : 1, prio == "U" ? 2 : 14))
                        .AddMinutes(_f.Random.Number(7 * 60, 19 * 60));

                char stat;
                if (stdyDt > _asOf) stat = 'S';
                else if (_f.Random.Bool(0.06f)) stat = 'X';
                else if (stdyDt > _asOf.AddHours(-6)) stat = _f.PickRandom('A', 'I', 'C');
                else stat = 'C';
                lineStatuses.Add(stat);
                if (stat == 'X') cancelReason ??= _f.PickRandom(cancelReasons);

                if (prio != "S")
                    appts.Add([dtlId, dtlId, room.Id, stdyDt.ToString("yyyyMMdd"), stdyDt.ToString("HHmm"),
                        (short)(mod is "MR" or "NM" ? 45 : mod == "CT" ? 20 : 15), stat == 'X' && cancelReason == "PTNS" ? "Y" : "N"]);

                ++stdyId;
                bool performed = stat is 'C' or 'I';
                var tech = _techs.Where(t => t.Fac == room.Fac).DefaultIfEmpty(_f.PickRandom(_techs)).ToList();
                studies.Add([stdyId, dtlId, pt, mod, proc.Cd, proc.Bp, prio,
                    performed ? room.Scanner : null, performed ? _f.PickRandom(tech).Id : null,
                    $"A{stdyDt:yy}{stdyId:D7}", stdyDt, stat.ToString(), $"2.25.{_f.Random.Replace("##############################")}"]);

                if (!performed) continue;

                // Series and storage
                var (minSer, maxSer, minImg, maxImg, mbPerImg) = mod switch
                {
                    "CT" => (2, 6, 50, 600, 0.5m), "MR" => (4, 10, 20, 300, 0.3m), "XR" => (1, 3, 1, 3, 15m),
                    "US" => (1, 3, 10, 80, 0.6m), "MG" => (4, 4, 1, 2, 40m), "NM" => (1, 3, 1, 120, 1m),
                    _ => (1, 4, 5, 60, 2m)
                };
                int serCount = _f.Random.Number(minSer, maxSer);
                for (short s = 1; s <= serCount; s++)
                {
                    int imgs = _f.Random.Number(minImg, maxImg);
                    series.Add([++serId, stdyId, s, _f.PickRandom(SeriesNames), imgs, $"2.25.{_f.Random.Replace("##############################")}"]);
                    var age = _asOf - stdyDt;
                    stor.Add([serId, serId, age.TotalDays < 90 ? "HOT" : age.TotalDays < 365 ? "WARM" : "COLD",
                        Math.Round(imgs * mbPerImg * (decimal)_f.Random.Double(0.8, 1.2), 2), stdyDt.AddHours(_f.Random.Number(1, 48))]);
                }

                // Contrast
                string? agent = mod switch
                {
                    "CT" when _f.Random.Bool(0.4f) => _f.PickRandom("IOD300", "IOD350"),
                    "MR" when _f.Random.Bool(0.3f) => "GAD01",
                    "FL" when _f.Random.Bool(0.5f) => "BAR01",
                    _ => null
                };
                if (agent is not null)
                    contrast.Add([stdyId, agent, Math.Round((decimal)_f.Random.Double(agent == "GAD01" ? 5 : 50, agent == "GAD01" ? 20 : 150), 1),
                        _f.Random.Bool(0.01f) ? "Y" : "N"]);

                if (stat != 'C') continue;

                // Report: turnaround depends on priority.
                double tatTarget = prio switch { "S" => 45, "U" => 180, _ => 900 };
                int tat = (int)Math.Max(5, tatTarget * Math.Exp(_f.Random.Double(-0.8, 0.9)));
                var signDt = stdyDt.AddMinutes(tat);
                bool prelim = signDt > _asOf || _f.Random.Bool(0.01f);
                bool addended = !prelim && _f.Random.Bool(0.03f);
                int rad = _f.Random.WeightedRandom(_radiologists.ToArray(), _radWeights);
                ++rptId;
                reports.Add([rptId, stdyId, rad, prelim ? "P" : addended ? "A" : "F",
                    stdyDt.AddMinutes(tat * 0.8), prelim ? null : signDt, prelim ? null : tat, _f.Random.Bool(0.04f) ? "Y" : "N"]);
                reportTxt.Add([rptId, _f.Lorem.Paragraph(), _f.Lorem.Sentence()]);
                if (addended)
                    addenda.Add([++addmId, rptId, rad, signDt.AddHours(_f.Random.Number(2, 72)), _f.Lorem.Sentence()]);

                // Charge
                if (_f.Random.Bool(0.95f))
                    charges.Add([++chgId, stdyId, proc.Cd, _primaryCarrier[pt], Math.Round(proc.Rvu * _f.Random.Number(85, 110), 2),
                        stdyDt.Date.AddDays(_f.Random.Number(1, 5)), _f.Random.WeightedRandom(["B", "P", "V"], [0.8f, 0.15f, 0.05f])]);
            }

            // Order status from its lines.
            string ordStat = lineStatuses.All(s => s == 'X') ? "X" : lineStatuses.Any(s => s is 'S' or 'A' or 'I') ? "O" : "F";
            ordHdr.Add([ordId, pt, _f.PickRandom(_referrers), room.Fac, prio, _f.Random.Bool(0.95f) ? dx : null, ordDt, ordStat,
                ordStat == "X" ? cancelReason : null, _f.Random.Bool(0.6f) ? _f.Lorem.Sentence(8) : null]);
        }

        await db.BulkInsertAsync("ORD_HDR", ordHdr);
        await db.BulkInsertAsync("ORD_DTL", ordDtl);
        await db.BulkInsertAsync("APPT_SCHED", appts);
        await db.BulkInsertAsync("STDY_HDR", studies);
        await db.BulkInsertAsync("SER_HDR", series);
        await db.BulkInsertAsync("IMG_STOR", stor);
        await db.BulkInsertAsync("STDY_CNTRST", contrast);
        await db.BulkInsertAsync("RPT_DTL", reports);
        await db.BulkInsertAsync("RPT_TXT", reportTxt);
        await db.BulkInsertAsync("RPT_ADDM", addenda);
        await db.BulkInsertAsync("CHG_HDR", charges);
    }

    private async Task SeedAuditAsync()
    {
        string[] events = ["LOGIN", "VIEW", "PRINT", "EXPORT"];
        float[] weights = [0.3f, 0.6f, 0.07f, 0.03f];
        var rows = new List<object?[]>();
        for (long id = 1; id <= 20000; id++)
            rows.Add([id, _f.Random.Number(1, _userCount), _f.Random.WeightedRandom(events, weights),
                _f.Date.Between(_asOf.AddYears(-1), _asOf), _f.Random.Bool(0.7f) ? $"STDY:{_f.Random.Number(1, 12000)}" : null]);
        await db.BulkInsertAsync("SYS_AUD_LOG", rows);
    }
}
