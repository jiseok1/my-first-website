using System;
using System.Collections.Generic;
using NXOpen;

public class HD_STRU_Handrail
{
    // ===== Stanchion 마스터 파트 =====
    private const string LIB_DIR =
        @"C:\Siemens\Designcenter2606\NXSTRUCTUREDESIGN\reuse\equipment\STRU_Handrail\";
    private const string PRT_STAY = "Stanchion_A1_Stay-1.prt";
    private const string PRT_NOSTAY = "Stanchion_A1_NoStay.prt";

    // ===== Stay 배치 규칙 =====
    private const int STAY_CYCLE = 3;
    private const bool AVOID_ADJACENT_STAY = true;

    // ===== Rail =====
    private static readonly double[] RAIL_HEIGHTS = { 1000.0, 615.0, 230.0 };
    private static readonly string[] RAIL_NAMES = { "TopRail", "MidRail1", "MidRail2" };

    // ===== 경로 =====
    private const double LINE_LENGTH = 5510.0;
    private const double SPACING = 1500.0;


    // ===== Rail 단면 사양 =====
    private const double RAIL_START_PROTRUDE = 35;   // 시작단 돌출량
    private const int SECTION_ORIGIN = 4;      // AlternateOrigin (저널 기준)

    private const double STANCHION_THICKNESS = 16.0;                              // 스탠션 두께
    private const double RAIL_END_PROTRUDE = STANCHION_THICKNESS + RAIL_START_PROTRUDE;  // 51.0
    private const double RAIL_JOINT_GAP = -16.0;   // 이웃 bay rail과 붙지 않도록 뒤로 물리는 양

    public static void Main(string[] args)
    {
        Session theSession = Session.GetSession();
        theSession.ListingWindow.Open();

        try
        {
            Run(theSession);
        }
        catch (Exception ex)
        {
            theSession.ListingWindow.WriteLine("");
            theSession.ListingWindow.WriteLine("=== 예외 발생 ===");
            theSession.ListingWindow.WriteLine(ex.GetType().Name + " : " + ex.Message);
            theSession.ListingWindow.WriteLine(ex.StackTrace);
        }
    }

    private static void Run(Session theSession)
    {
        Part parentPart = theSession.Parts.Work;
        Part originalDisplay = theSession.Parts.Display;

        theSession.ListingWindow.WriteLine("=====================================");
        theSession.ListingWindow.WriteLine(" 부모 구조물 : " + parentPart.Name);
        theSession.ListingWindow.WriteLine(" (표시 파트  : " + originalDisplay.Name + ")");
        theSession.ListingWindow.WriteLine("=====================================");

        // ---------- 표시 파트를 부모 구조물로 전환 ----------
        PartLoadStatus pls1;
        theSession.Parts.SetActiveDisplay(parentPart,
            DisplayPartOption.AllowAdditional,
            PartDisplayPartWorkPartOption.UseLast, out pls1);
        pls1.Dispose();

        try
        {
            // ---------- 1. 경로 스케치 (부모 구조물 안에) ----------
            CreatePathSketch(theSession, parentPart, LINE_LENGTH);

            Point3d lineStart = new Point3d(0.0, 0.0, 0.0);
            Point3d lineEnd = new Point3d(LINE_LENGTH, 0.0, 0.0);

            List<double> distances = ComputeDistances(LINE_LENGTH, SPACING);
            int bayCount = distances.Count - 1;

            theSession.ListingWindow.WriteLine(
                "Stanchion " + distances.Count + "개 → bay " + bayCount + "개");

            // ---------- 2. bay 구조물 생성 + 전체 Stanchion 배치 ----------
            Part[] bayParts = new Part[bayCount];
            for (int i = 0; i < bayCount; i++)
            {
                bayParts[i] = CreateStructure(theSession, parentPart, "Handrail", "Handrail Bay " + i.ToString("00"));

                theSession.ListingWindow.WriteLine("");
                theSession.ListingWindow.WriteLine("[" + i.ToString("00") + "] " + bayParts[i].Name);

                PlaceStanchionsForBay(theSession, bayParts[i], i, bayCount, distances, lineStart, lineEnd);
            }

            // ---------- 3. bay 순서대로 Rail Line + Member ----------
         /*
            for (int i = 0; i < bayCount; i++)
            {
                BuildBayRail(theSession, bayParts[i], i, bayCount, distances, lineStart, lineEnd);
            }

            theSession.ListingWindow.WriteLine("");
            theSession.ListingWindow.WriteLine("=== 완료 ===");
         */
            // ---------- 3. bay 순서대로 Rail Line + Member ----------
            int testBayCount = 1;   // ← 테스트용: 여기 숫자만 늘려가며 진행
            for (int i = 0; i < testBayCount; i++)
            {
                BuildBayRail(theSession, bayParts[i], i, bayCount, distances, lineStart, lineEnd);
            }

        }
        finally
        {
            // ---------- 표시 파트를 원래대로 복원 ----------
            PartLoadStatus pls2;
            theSession.Parts.SetActiveDisplay(originalDisplay,
                DisplayPartOption.AllowAdditional,
                PartDisplayPartWorkPartOption.UseLast, out pls2);
            pls2.Dispose();
        }
    }

    /// <summary>ownerPart 하위에 Structure를 만들고, 새 구조물 파트를 반환</summary>
    private static Part CreateStructure(Session theSession, Part ownerPart,
                                        string fileName, string description)
    {
        theSession.Parts.SetWork(ownerPart);

        var b = ownerPart.Features.StructureDesignCollection
                         .CreateStructureDesignCreateStructureBuilder();

        Point3d org = new Point3d(0.0, 0.0, 0.0);
        b.UpOrientation = ownerPart.Directions.CreateDirection(
            org, new Vector3d(0.0, 0.0, 1.0), SmartObject.UpdateOption.AfterModeling);
        b.ReferenceOrientation = ownerPart.Directions.CreateDirection(
            org, new Vector3d(1.0, 0.0, 0.0), SmartObject.UpdateOption.AfterModeling);

        b.Catalog = "EN-DIN";
        b.FileName = fileName;
        b.DesignName = "Structure";
        b.Description = description;

        b.Commit();
        b.Destroy();

        return theSession.Parts.Work;      // 새 구조물로 전환됨
    }

    /// <summary>경로 방향 단위벡터 계산 (공통 사용)</summary>
    private static void ComputeUnitVector(Point3d startPt, Point3d endPt, out double ux, out double uy, out double uz)
    {
        double dx = endPt.X - startPt.X;
        double dy = endPt.Y - startPt.Y;
        double dz = endPt.Z - startPt.Z;
        double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        ux = dx / len; uy = dy / len; uz = dz / len;
    }

    /// <summary>해당 bay의 Stanchion 배치</summary>
    private static void PlaceStanchionsForBay(Session theSession, Part bayPart,
                                              int bay, int bayCount,
                                              List<double> distances, Point3d startPt, Point3d endPt)
    {
        double ux, uy, uz;
        ComputeUnitVector(startPt, endPt, out ux, out uy, out uz);

        Matrix3x3 orientation = new Matrix3x3();
        orientation.Xx = 1.0; orientation.Xy = 0.0; orientation.Xz = 0.0;
        orientation.Yx = 0.0; orientation.Yy = 1.0; orientation.Yz = 0.0;
        orientation.Zx = 0.0; orientation.Zy = 0.0; orientation.Zz = 1.0;

        List<int> stIdxList = new List<int>();
        stIdxList.Add(bay);
        if (bay == bayCount - 1) stIdxList.Add(bay + 1);

        foreach (int si in stIdxList)
        {
            double d = distances[si];
            bool withStay = NeedsStay(si, distances.Count);

            Point3d stPos = new Point3d(
                startPt.X + ux * d, startPt.Y + uy * d, startPt.Z + uz * d);

            string prtFile = withStay ? PRT_STAY : PRT_NOSTAY;
            string compName = (withStay ? "Stanchion_A1_Stay-1" : "Stanchion_A1_NoStay") + "_" + si.ToString("00");

            NXOpen.Assemblies.Component comp = AddUniqueStanchion(
                theSession, bayPart, LIB_DIR + prtFile, compName, stPos, orientation);

            theSession.ListingWindow.WriteLine(
                "   Stanchion[" + si.ToString("00") + "] " + (comp != null ? "OK" : "실패") +
                "  위치 " + d.ToString("0.0") + "  " + (withStay ? "STAY" : "----"));
        }
    }

    /// <summary>해당 bay의 Rail 라인 + Member 생성</summary>
    private static void BuildBayRail(Session theSession, Part bayPart, int bay, int bayCount,
                                     List<double> distances, Point3d startPt, Point3d endPt)
    {
        double ux, uy, uz;
        ComputeUnitVector(startPt, endPt, out ux, out uy, out uz);

        theSession.ListingWindow.WriteLine("");
        theSession.ListingWindow.WriteLine("[Rail " + bay.ToString("00") + "] " + bayPart.Name);

        // 각 bay의 Rail은 양쪽 Stanchion의 마주보는(안쪽) face에서 끊어지도록,
        // Stanchion 중심에서 두께 절반(STANCHION_THICKNESS / 2)만큼 안쪽으로 물려서 그린다.
        double d1 = distances[bay] + STANCHION_THICKNESS / 2.0;
        double d2 = distances[bay + 1] - STANCHION_THICKNESS / 2.0;

        Line[] railLines = new Line[RAIL_HEIGHTS.Length];

        for (int r = 0; r < RAIL_HEIGHTS.Length; r++)
        {
            double h = RAIL_HEIGHTS[r];

            Point3d p1 = new Point3d(
                startPt.X + ux * d1, startPt.Y + uy * d1, startPt.Z + uz * d1 + h);
            Point3d p2 = new Point3d(
                startPt.X + ux * d2, startPt.Y + uy * d2, startPt.Z + uz * d2 + h);

            railLines[r] = bayPart.Curves.CreateLine(p1, p2);
            railLines[r].SetName(RAIL_NAMES[r]);

            theSession.ListingWindow.WriteLine(
                "   " + RAIL_NAMES[r].PadRight(9) +
                " Z=" + h.ToString().PadLeft(5) +
                "   X " + p1.X.ToString("0.0") + " → " + p2.X.ToString("0.0"));
        }

        bool protrudeStart = (bay == 0);
        bool protrudeEnd = (bay == bayCount - 1);

        //if (bay == 0)
            //CreateRailMembers(theSession, bayPart, railLines, protrudeStart, protrudeEnd, bay);


    }

    //ADD TO COPY ASSEMBLY 적용하기 위해 -> COMPONENT 이름 달리
    private const string CLONE_OUT_DIR = @"C:\NX TEST";

    private static NXOpen.Assemblies.Component AddUniqueStanchion(
    Session theSession, Part bayPart,
    string masterPath, string compName, Point3d pos, Matrix3x3 ori)
    {
        NXOpen.Assemblies.Component root = bayPart.ComponentAssembly.RootComponent;

        // ---- 배치 전 스냅샷 ----
        List<NXOpen.Tag> beforeTags = new List<NXOpen.Tag>();
        if (root != null)
            foreach (NXOpen.Assemblies.Component c in root.GetChildren())
                beforeTags.Add(c.Tag);

        // ① 원본 배치
        PartLoadStatus pls1;
        NXOpen.Assemblies.Component comp = bayPart.ComponentAssembly.AddComponent(
            masterPath, "Entire Part", compName, pos, ori, -1, out pls1);
        pls1.Dispose();

        if (comp == null) return null;

        NXObject nullObj = null;
        theSession.ToolingSession.CreateComponentPattern(comp, nullObj);

        // ---- 새로 생긴 컴포넌트 찾기 (추측 대신 비교) ----
        root = bayPart.ComponentAssembly.RootComponent;
        NXOpen.Assemblies.Component freshComp = null;
        if (root != null)
        {
            foreach (NXOpen.Assemblies.Component c in root.GetChildren())
            {
                if (beforeTags.Contains(c.Tag)) continue;
                freshComp = c;
                break;
            }
        }

        if (freshComp == null)
        {
            theSession.ListingWindow.WriteLine("      !! 새 컴포넌트를 못 찾음: " + compName);
            return comp;   // 폴백
        }

        // ③ Clone (Rename) — 고유 파트로 교체
        NXOpen.Tooling.CloneObject clone = theSession.ToolingSession.CreateCloneObject(
            NXOpen.Tooling.ToolingApplication.ReuseLibrary,
            NXOpen.Tooling.ToolingCloneaction.InNative);

        clone.CloneMethod = NXOpen.Tooling.ToolingClonemethod.Rename;
        clone.OutputFolder = CLONE_OUT_DIR;
        clone.AddAssembly(masterPath);
        clone.BuildAllClonePartItems(bayPart);

        string clonedName = clone.Commit();
        clone.Dispose();

        // ④ 작업 파트를 bay로 복귀
        //theSession.Parts.SetWork(bayPart);

        theSession.ListingWindow.WriteLine("      → clone: " + clonedName);
        return freshComp;
    }


    /// <summary>경로 스케치 생성 (최상위 파트)</summary>
    private static void CreatePathSketch(Session theSession, Part targetPart, double lineLength)
    {
        theSession.BeginTaskEnvironment();

        var sketchBuilder = targetPart.Sketches.CreateSimpleSketchInPlaceBuilder();
        sketchBuilder.UseWorkPartOrigin = false;

        Point csysPoint = targetPart.Points.CreatePoint(new Point3d(0.0, 0.0, 0.0));

        Matrix3x3 identity = new Matrix3x3();
        identity.Xx = 1.0; identity.Xy = 0.0; identity.Xz = 0.0;
        identity.Yx = 0.0; identity.Yy = 1.0; identity.Yz = 0.0;
        identity.Zx = 0.0; identity.Zy = 0.0; identity.Zz = 1.0;

        Plane basePlane = targetPart.Planes.CreateFixedTypePlane(
            new Point3d(0.0, 0.0, 0.0), identity, SmartObject.UpdateOption.WithinModeling);
        Direction xDir = targetPart.Directions.CreateDirection(
            new Point3d(0.0, 0.0, 0.0), new Vector3d(1.0, 0.0, 0.0),
            SmartObject.UpdateOption.WithinModeling);
        Xform xform = targetPart.Xforms.CreateXformByPlaneXDirPoint(
            basePlane, xDir, csysPoint, SmartObject.UpdateOption.WithinModeling, 0.625, false, false);
        CartesianCoordinateSystem csys = targetPart.CoordinateSystems.CreateCoordinateSystem(
            xform, SmartObject.UpdateOption.WithinModeling);

        sketchBuilder.CoordinateSystem = csys;

        Sketch pathSketch = (Sketch)sketchBuilder.Commit();
        sketchBuilder.Destroy();

        Session.UndoMarkId updMark = theSession.SetUndoMark(
            Session.MarkVisibility.Invisible, "update");
        theSession.UpdateManager.DoUpdate(updMark);

        pathSketch.Activate(Sketch.ViewReorient.True);
        theSession.ActiveSketch.SetName("HANDRAIL_PATH");

        SketchLineBuilder lineBuilder = targetPart.Sketches.CreateLineBuilder();
        lineBuilder.SnapStartPoint(new Point3d(0.0, 0.0, 0.0));
        lineBuilder.SnapEndPoint(new Point3d(lineLength, 0.0, 0.0));
        lineBuilder.Length.SetFormula(lineLength.ToString());
        lineBuilder.Angle.SetFormula("0");
        lineBuilder.RelativeAngle.SetFormula("0");
        lineBuilder.Commit();
        lineBuilder.Destroy();

        theSession.ActiveSketch.CalculateStatus();
        theSession.ActiveSketch.Deactivate(Sketch.ViewReorient.True, Sketch.UpdateLevel.Model);
        theSession.DeleteUndoMarksSetInTaskEnvironment();
        theSession.EndTaskEnvironment();

        theSession.ListingWindow.WriteLine("경로 스케치 생성 (길이 " + lineLength + ")");
    }

    private static List<double> ComputeDistances(double totalLength, double spacing)
    {
        const double tol = 1e-6;
        List<double> distances = new List<double>();
        double d = 0.0;
        while (d < totalLength - tol)
        {
            distances.Add(d);
            d += spacing;
        }
        distances.Add(totalLength);
        return distances;
    }

    private static bool NeedsStay(int index, int count)
    {
        if (index == 0) return true;
        if (index == count - 1) return true;
        if (index % STAY_CYCLE == 0)
        {
            if (AVOID_ADJACENT_STAY && index == count - 2) return false;
            return true;
        }
        return false;
    }

    private static void CreateRailMembers(Session theSession, Part bayPart, Line[] railLines,
                                      bool protrudeStart, bool protrudeEnd, int bay)
    {
        var container = bayPart.Features.StructureDesignCollection
                               .CreateStructureDesignContainerBuilder();
        container.SelectStructure = bayPart;
        container.Commit();
        container.Destroy();

        //TOPRAIL
        string[] topRailParamNames = new string[] { "Material","Standard","Grade","Group_Ref","Group","Size",
                                    "Description","d","t","WeldThickness",
                                    "End1Clearance","End2Clearance","Radius" };
        string[] topRailParamValues = new string[] { "Steel","EN 10219-2","S235JR",
                                    "RoundTube_Materials_Group01","RoundTube_Materials_Group01",
                                    "42.7 x 3.25","42.7 x 3.25 Round Tube - Steel",
                                    "42.7","3.25","3.25","0","0","21.35" };

        //MIDRAIL
        string[] midRailParamNames = new string[] { "Material","Standard","Grade","Size","Description",
                                  "d","WeldThickness","End1Clearance","End2Clearance","Radius" };
        string[] midRailParamValues = new string[] { "Steel","EN 10278","S235JR","19","19 Round Solid - Steel",
                                    "19","19","0","0","9.5" };

        // --- TopRail ---
        CreateMember(theSession, bayPart, new Line[] { railLines[0] }, "Round Tube", "42.7 x 3.25",
                     topRailParamNames, topRailParamValues,
                     protrudeStart, protrudeEnd, "TopRail");

        // --- MidRail1 ---
        CreateMember(theSession, bayPart, new Line[] { railLines[1] }, "Round Solid", "19",
                     midRailParamNames, midRailParamValues,
                     protrudeStart, protrudeEnd, "MidRail1");

        // --- MidRail2 ---
        CreateMember(theSession, bayPart, new Line[] { railLines[2] }, "Round Solid", "19",
                     midRailParamNames, midRailParamValues,
                     protrudeStart, protrudeEnd, "MidRail2");
    }

    private static void CreateMember(Session theSession, Part bayPart, Line[] paths, string sectionType, string size,
                                    string[] paramNames, string[] paramValues,
                                    bool protrudeStart, bool protrudeEnd, string label)
    {
        NXOpen.Features.StructureDesign.Member nullMember = null;
        var mb = bayPart.Features.StructureDesignCollection
                        .CreateStructureDesignMemberBuilder(nullMember);

        // ----- 단면 사양 -----
        var stock = mb.StockData;
        stock.SetSectionType(sectionType);
        stock.SetSectionSubType1("");
        stock.SetSectionSubType2("");
        stock.UpdateParametersUsingRules();
        stock.EditPrimaryParameter("Size", size);
        stock.CacheSpreadsheetData();
        stock.UpdateSpreadsheetData(paramNames, paramValues);

        // ----- 배치 파라미터 -----
        mb.MemberPathStart.PathOffset.SetFormula("0");
        mb.MemberPathEnd.PathOffset.SetFormula("0");
        mb.XOffset.SetFormula("0");
        mb.YOffset.SetFormula("0");
        mb.StartLimit.SetFormula(protrudeStart ? RAIL_START_PROTRUDE.ToString() : "0");
        mb.EndLimit.SetFormula(protrudeEnd ? RAIL_END_PROTRUDE.ToString() : "0");
        mb.FileName = label;
        mb.StartLimit.SetFormula(protrudeStart ? RAIL_START_PROTRUDE.ToString() : (RAIL_JOINT_GAP).ToString());
        mb.EndLimit.SetFormula(protrudeEnd ? RAIL_END_PROTRUDE.ToString() : (RAIL_JOINT_GAP).ToString());

        // ----- 경로 등록 -----
        mb.PathGeometry.SetAllowedEntityTypes(Section.AllowTypes.OnlyCurves);
        mb.PathGeometry.AllowSelfIntersection(true);
        mb.PathGeometry.AllowDegenerateCurves(false);

        foreach (Line ln in paths)
        {
            var opts = bayPart.ScRuleFactory.CreateRuleOptions();
            opts.SetSelectedFromInactive(false);

            IBaseCurve[] curves = new IBaseCurve[1];
            curves[0] = ln;
            CurveDumbRule rule = bayPart.ScRuleFactory.CreateRuleBaseCurveDumb(curves, opts);
            opts.Dispose();

            // 라인 중점을 help point로
            Point3d s = ln.StartPoint;
            Point3d e = ln.EndPoint;
            Point3d helpPt = new Point3d((s.X + e.X) / 2, (s.Y + e.Y) / 2, (s.Z + e.Z) / 2);

            SelectionIntentRule[] rules = new SelectionIntentRule[1];
            rules[0] = rule;
            NXObject nullObj = null;
            mb.PathGeometry.AddToSection(rules, ln, nullObj, nullObj, helpPt,
                                         Section.Mode.Create, false);
        }

        // ----- 경로 정합 -----
        NXObject[] outputs;
        mb.PathGeometry.GetOutputCurves(out outputs);
        for (int i = 0; i < outputs.Length; i++)
            mb.MakeLinkOnFlyCurveConsistent((Line)outputs[i]);
        mb.MakePathGeometryConsistent();

        // ----- 단면 원점 -----
        mb.AlternateOrigin = SECTION_ORIGIN;
        mb.MoveOrigins(0, SECTION_ORIGIN);
        mb.PopulateSketchInfo(true);
        mb.StockData.ImportSketch();

        mb.Commit();
        mb.Destroy();


    }
    public static int GetUnloadOption(string dummy)
    {
        return (int)Session.LibraryUnloadOption.Immediately;
    }
}
