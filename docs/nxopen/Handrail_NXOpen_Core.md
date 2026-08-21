# NX Open — Handrail_NXOpen (Stanchion/Rail 자동 생성 + Extend Member) 코어 정리

`HD_STRU_Handrail` (선박 Handrail 자동모델링 DLL)에서 뽑아낸 재사용 패턴 모음.
NX 기본 Handrail 피처가 못 하는 것(Kick Plate, 꺾인 Top Rail, 추가 Stanchion, 개별 수정/절단)을
Structure Design의 개별 피처(New Structure / Member / Extend Member)로 조립해서 대체하는 접근.

---

## 1. 전체 계층 구조

```
부모 구조물 (사용자가 미리 수동으로 New Structure 생성 → Work Part)
  └─ Bay 00 (CreateStructureDesignCreateStructureBuilder, DLL이 자동 생성)
       └─ Stanchion 컴포넌트 × 2 (양 끝)
       └─ Rail Member × 3 (TopRail, MidRail1, MidRail2)
  └─ Bay 01
       └─ Stanchion × 2 (앞 bay와 경계 Stanchion 공유)
       └─ Rail Member × 3
  └─ ...
```

- 부모 구조물은 `theSession.Parts.SetActiveDisplay(parentPart, ...)`로 표시 파트만 바꾸고,
  실제 신규 구조물은 `CreateStructure()`가 `ownerPart`(=parentPart) 밑에 자식으로 생성한다.
- **작업 순서는 2단계로 분리한다** (한 번에 Stanchion+Rail을 같이 만들지 않음):
  1. 전체 bay에 대해 **Stanchion만 모두 배치** (경계 Stanchion 중복 배치 방지: 마지막 bay에서만 끝점 Stanchion도 같이 찍음)
  2. bay 순서대로 **Rail Line 3개 → Member 3개 → (수동/예정: Extend Member)** 를 반복

이렇게 분리하면 Stanchion 위치가 먼저 전부 확정되고, Rail은 그 확정된 Stanchion 사이를 잇는 것이라
중간에 실패해도 재시작 지점을 bay 단위로 좁힐 수 있다.

```csharp
Part[] bayParts = new Part[bayCount];
for (int i = 0; i < bayCount; i++)
{
    bayParts[i] = CreateStructure(theSession, parentPart, "Handrail", "Handrail Bay " + i.ToString("00"));
    PlaceStanchionsForBay(theSession, bayParts[i], i, bayCount, distances, lineStart, lineEnd);
}
for (int i = 0; i < bayCount; i++)
{
    BuildBayRail(theSession, bayParts[i], i, bayCount, distances, lineStart, lineEnd);
}
```

---

## 2. Stanchion 배치 — Reuse Library 인스턴스 중복 문제와 해법

### 2.1 문제

여러 bay가 **같은 프로토타입 .prt**(`Stanchion_A1_Stay-1.prt` 등)를 `AddComponent`로 반복 참조하면,
이후 Extend Member가 face를 찾을 때 **엉뚱한 인스턴스**를 링크하는 버그가 있다
(NX 자체도 `HandrailSettingsBuilder.CreateUniqueStanchions = true` preference로 이 문제를 인정하고 있음 —
즉 "인스턴스별 실제 파일 분리"가 워크어라운드가 아니라 NX의 정식 해법).

### 2.2 해법 — "Add Copy to Assembly" 패턴으로 인스턴스별 고유 .prt 생성

```csharp
private const string CLONE_OUT_DIR = @"C:\NX TEST";   // 스크래치 출력 폴더

private static NXOpen.Assemblies.Component AddUniqueStanchion(
    Session theSession, Part bayPart, string masterPath, string compName, Point3d pos, Matrix3x3 ori)
{
    // 1) 배치 전 자식 컴포넌트 Tag 스냅샷 (새로 생긴 것 찾기용 — 이름 문자열 추측은 신뢰 불가)
    NXOpen.Assemblies.Component root = bayPart.ComponentAssembly.RootComponent;
    List<NXOpen.Tag> beforeTags = new List<NXOpen.Tag>();
    if (root != null)
        foreach (NXOpen.Assemblies.Component c in root.GetChildren())
            beforeTags.Add(c.Tag);

    // 2) 일반 배치
    PartLoadStatus pls1;
    NXOpen.Assemblies.Component comp = bayPart.ComponentAssembly.AddComponent(
        masterPath, "Entire Part", compName, pos, ori, -1, out pls1);
    pls1.Dispose();
    if (comp == null) return null;

    // (패턴 생성 호출 — 저널에서 유래, 정확한 필요성 재검증 필요하지만 현재 동작 확인됨)
    NXObject nullObj = null;
    theSession.ToolingSession.CreateComponentPattern(comp, nullObj);

    // 3) 스냅샷 diff로 "진짜 새로 생긴" 컴포넌트 재획득
    root = bayPart.ComponentAssembly.RootComponent;
    NXOpen.Assemblies.Component freshComp = null;
    if (root != null)
        foreach (NXOpen.Assemblies.Component c in root.GetChildren())
        {
            if (beforeTags.Contains(c.Tag)) continue;
            freshComp = c;
            break;
        }
    if (freshComp == null) return comp;   // 못 찾으면 방어적으로 원본 반환

    // 4) Reuse Library "Add Copy to Assembly" — 인스턴스 전용 실제 파일 생성
    NXOpen.Tooling.CloneObject clone = theSession.ToolingSession.CreateCloneObject(
        NXOpen.Tooling.ToolingApplication.ReuseLibrary, NXOpen.Tooling.ToolingCloneaction.InNative);
    clone.CloneMethod = NXOpen.Tooling.ToolingClonemethod.Rename;
    clone.OutputFolder = CLONE_OUT_DIR;
    clone.AddAssembly(masterPath);
    clone.BuildAllClonePartItems(bayPart);
    string clonedName = clone.Commit();
    clone.Dispose();

    return freshComp;
}
```

**핵심 함정 — `SetWorkComponent`를 쓰지 않는다 ("방법 A")**

이 패턴을 저널에서 그대로 옮기면 클론 전에 `SetWorkComponent(freshComp)` 호출이 들어있는 경우가 많은데,
`bayPart.ComponentAssembly.RootComponent.GetChildren()`으로 얻은 컴포넌트는
"디스플레이 트리 occurrence"가 아니라 **파트 자체의 정의 컨텍스트**라서
`SetWorkComponent`에 넘기면 `"Attempted to set invalid part to be the work part"` 에러가 난다.
→ **`SetWorkComponent` 호출과 뒤이은 `SetWork(bayPart)` 복원 호출을 완전히 제거**하면 동일하게 정상 동작한다
(현재 코드에서 확정 검증됨).

### 2.3 새로 생긴 컴포넌트를 찾는 일반 원칙

- `AddComponent()`가 리턴하는 `Component` 핸들을 이후 단계(`SetWorkComponent` 등)에 직접 넘기지 말 것.
- `FindObject("COMPONENT " + name + " 1")` 처럼 **꼬리 번호를 추측하는 문자열**은 쓰지 말 것
  (그 번호는 NX 내부 카운터라 항상 1이 아님 → "No object found with this name" 에러).
- 대신 **배치 전/후 `GetChildren()`의 Tag 리스트를 스냅샷 diff**해서 새로 생긴 것만 골라내는 방식이
  Stanchion 컴포넌트, Rail Member 둘 다에서 가장 신뢰도 높게 동작했다.

### 2.4 컴포넌트 이름 부여

- `AddComponent`의 3번째 인자(Component Name)가 실제로 유효하게 반영된다.
- 반면 Structure Design **Member**는 `SetName()`이 커밋 후 무시되고,
  **`mb.FileName = label;`이 유일하게 먹히는 네이밍 방법**이다 (아래 4절 참고).
- bay 하위 파트 자체(`Handrail_29`, `Handrail_30`, ...)가 이미 구조물 생성 시점에 고유 번호를 갖기 때문에,
  그 안에 생성되는 Member 이름에 `B00_` 같은 bay 태그를 별도로 붙일 필요가 없다
  (상위 파트 이름만으로 이미 bay 간 구분이 된다).

---

## 3. Stay/NoStay 배치 규칙

```csharp
private const int STAY_CYCLE = 3;
private const bool AVOID_ADJACENT_STAY = true;

private static bool NeedsStay(int index, int count)
{
    if (index == 0) return true;              // 시작단은 항상 Stay
    if (index == count - 1) return true;       // 끝단도 항상 Stay
    if (index % STAY_CYCLE == 0)
    {
        if (AVOID_ADJACENT_STAY && index == count - 2) return false;  // 끝단 바로 앞은 스킵(밀집 방지)
        return true;
    }
    return false;
}
```

---

## 4. Rail Line 생성 위치 — Stanchion 안쪽 face 기준

Rail Line의 시작/끝점은 **Stanchion 중심에서 두께의 절반(`STANCHION_THICKNESS/2`)만큼 안쪽으로 물려서** 그린다.
즉 각 bay 라인의 두 끝점은 그 bay를 감싸는 두 Stanchion의 **서로 마주보는(안쪽) face** 위치가 된다.

```csharp
private const double STANCHION_THICKNESS = 16;

double d1 = distances[bay]     + STANCHION_THICKNESS / 2.0;   // 시작 Stanchion의 안쪽 face
double d2 = distances[bay + 1] - STANCHION_THICKNESS / 2.0;   // 끝 Stanchion의 안쪽 face
```

이 두 점 사이로 TopRail/MidRail1/MidRail2 3개 라인을 높이(Z)만 다르게 긋는다.

---

## 5. Member(Rail) 생성 — StockData 프라이밍 + PathGeometry

`AssignMember`(Frame3D 문서 5절)와 동일한 패턴이나, Structure Design의 **Member** 빌더를 쓴다.

```csharp
var mb = bayPart.Features.StructureDesignCollection.CreateStructureDesignMemberBuilder(null);
var stock = mb.StockData;
stock.SetSectionType(sectionType);          // "Round Tube" / "Round Solid"
stock.SetSectionSubType1("");
stock.SetSectionSubType2("");
stock.UpdateParametersUsingRules();          // 1차: 목록 로드
stock.EditPrimaryParameter("Size", size);
stock.CacheSpreadsheetData();
stock.UpdateSpreadsheetData(paramNames, paramValues);   // 2차: 파라미터 일괄 지정

mb.MemberPathStart.PathOffset.SetFormula("0");
mb.MemberPathEnd.PathOffset.SetFormula("0");
mb.XOffset.SetFormula("0");
mb.YOffset.SetFormula("0");
mb.FileName = label;                         // ★ Member 유일한 유효 네이밍 수단
mb.StartLimit.SetFormula(protrudeStart ? RAIL_START_PROTRUDE.ToString() : RAIL_JOINT_GAP.ToString());
mb.EndLimit.SetFormula(protrudeEnd   ? RAIL_END_PROTRUDE.ToString()   : RAIL_JOINT_GAP.ToString());

mb.PathGeometry.SetAllowedEntityTypes(Section.AllowTypes.OnlyCurves);
mb.PathGeometry.AllowSelfIntersection(true);
mb.PathGeometry.AllowDegenerateCurves(false);
// ... SelectionIntentRule 컬렉터로 라인 추가 (Frame3D 문서 5.3과 동일 패턴) ...

NXObject[] outputs;
mb.PathGeometry.GetOutputCurves(out outputs);
for (int i = 0; i < outputs.Length; i++)
    mb.MakeLinkOnFlyCurveConsistent((Line)outputs[i]);
mb.MakePathGeometryConsistent();

mb.AlternateOrigin = SECTION_ORIGIN;   // 4 = 저널 기준 단면 중심
mb.MoveOrigins(0, SECTION_ORIGIN);
mb.PopulateSketchInfo(true);
mb.StockData.ImportSketch();

mb.Commit();
mb.Destroy();
```

### 5.1 Start/EndLimit 오프셋 값의 기하학적 의미 (핵심 — 값 도출 근거)

Rail Line의 끝점은 이미 "Stanchion 안쪽 face" 위치(4절)에 있으므로, `StartLimit`/`EndLimit`은
그 안쪽 face 기준으로 **얼마나 더 밀어내야 최종 물리적 목표 지점에 닿는가**를 나타낸다.

| 상황 | 목표 지점 | 라인 끝점 기준 위치 | 필요한 Limit 값 |
|---|---|---|---|
| 구조물 시작단 (bay==0의 시작) | Stanchion 바깥쪽으로 `RAIL_PROTRUDE`(35)만큼 돌출 | Stanchion 중심 기준 **안쪽**(+`STANCHION_THICKNESS/2`) | `STANCHION_THICKNESS/2`(안쪽→중심) + `STANCHION_THICKNESS/2`(중심→바깥쪽 face) + `RAIL_PROTRUDE` = **`STANCHION_THICKNESS + RAIL_PROTRUDE` = 51** |
| 구조물 끝단 (마지막 bay의 끝) | 동일 (대칭) | 동일 | 동일 = **51** |
| bay와 bay 사이 이음부(중간 Stanchion) | 정확히 그 Stanchion의 마주보는 face (돌출 없음) | 이미 그 face 위치(4절 공식대로 안쪽으로 물려 그림) | **0** |

```csharp
private const double RAIL_PROTRUDE = 35;                                       // 시작/끝단 순수 돌출량
private const double STANCHION_THICKNESS = 16;
private const double RAIL_START_PROTRUDE = STANCHION_THICKNESS + RAIL_PROTRUDE; // = 51
private const double RAIL_END_PROTRUDE   = STANCHION_THICKNESS + RAIL_PROTRUDE; // = 51
private const double RAIL_JOINT_GAP      = 0.0;
```

> **주의**: 이 51/0 값은 **4절의 "안쪽 face 기준" 라인 그리기 공식과 반드시 세트로 맞물려 있다.**
> 만약 라인 시작점을 Stanchion **바깥쪽** face 기준(`distances[bay] - STANCHION_THICKNESS/2`)으로 그리도록 바꾸면,
> 이미 중심→바깥쪽 face 만큼은 라인 자체에 반영되어 있으므로 `RAIL_START_PROTRUDE`는 `RAIL_PROTRUDE` 그대로인 **35**가 되어야 한다.
> 즉 이 상수는 "물리적으로 몇 mm 튀어나와야 하는가"가 아니라 **"현재 라인 끝점 기준(어느 쪽 face인지)에서 몇 mm를 더 밀어야 하는가"**이므로,
> 라인 그리기 기준을 바꿀 때마다 반드시 같이 재검산해야 한다. Extend Member 저널로 실측 검증한 값(35 / 0)은
> **바깥쪽 face 기준선**일 때의 값이었고, 현재(안쪽 face 기준)는 여기에 `STANCHION_THICKNESS`(16)를 더한 51 / 0이 맞다.

---

## 6. Extend Member — Rail 끝을 이웃 Stanchion face에 연관(WAVE) 연결

목표: Stanchion이 나중에 이동해도 Rail 끝단이 자동으로 따라가도록, Rail Member의 끝 face를
이웃 Stanchion의 face에 **WAVE Geometry Linker로 연관 연결**한다. (현재는 NX UI로 bay별 수동 적용 중 —
자동화 대상으로 다음 단계에 구현 예정.)

### 6.1 저널에서 확인된 흐름 (2단계 — bay0의 시작단, bay0/bay1 이음부)

```
CreateStructureDesignExtendMemberBuilder
  .SelectEndFaces.Add(memberEndFace, view, point)   // Rail Member 3개(Top/Mid1/Mid2)의 같은 쪽 끝 face
  → ExtractFaceBuilder                               // 대상 Stanchion의 face를 CommitCreateOnTheFly로 링크 지오메트리화
      .CommitCreateOnTheFly()
  → WaveLinkRepository.SetBuilder / SetLink          // 컴포넌트 경계를 넘는 연관 링크 생성
  → Datum Plane (LINKED_FACE 기반)
      .SetGeometry(...)
      .Expression.RightHandSide = "<offset>"          // ★ 5.1의 Limit 값과 동일한 의미의 오프셋
      .SetAlternate(AlternateType.One)
  → Commit()
```

### 6.2 실측 오프셋 값 (저널 캡처, 바깥쪽 face 기준선일 때)

- 구조물 시작단(돌출 필요): `RightHandSide = "35"` (= `RAIL_PROTRUDE`)
- bay/bay 이음부(돌출 없음): `RightHandSide = "0"`

→ 현재 코드(안쪽 face 기준선)로 이 자동화를 이식할 때는 5.1 표와 동일하게
시작/끝단은 **51**, 이음부는 **0**을 써야 한다 (Member의 `StartLimit`/`EndLimit`과 동일한 상수 재사용 가능).

### 6.3 다음 구현 단계 (미완료)

- Extend Member 대상 Member/Stanchion face를 **하드코딩된 `FindObject("FACE n")` 문자열 매칭**으로 잡을지,
  아니면 Member/Stanchion 생성 시점에 **Body/Face 레퍼런스를 직접 캡처**해서 넘길지 결정 필요
  (전자는 저널 그대로라 빠르지만 face 인덱스가 형상 변경에 취약, 후자가 더 견고함).
- bay별 반복 워크플로우: `BuildBayRail()` 뒤에 `ApplyExtendMember(bayPart, bay, ...)` 호출을 추가해서
  "Line → Member → Extend Member" 3단계를 bay 루프 안에서 완결시키는 것이 최종 목표
  (현재는 Member까지만 자동, Extend Member는 NX UI로 수동 적용 중).

---

## 7. 부작용 — Member 생성 시 자동 생성되는 Point 처리

Structure Design Member를 커밋하면 내부적으로 "Linked Composite Curve"에 딸린 Point가
(관찰상 12개 안팎) Member의 하위 파트에 자동 생성되어 화면에 잡음으로 보인다.

- **절대 `AddObjectsToDeleteList` + `DoUpdate`로 지우지 말 것.**
  - 스코프를 잘못 잡으면(예: 새로 생긴 컴포넌트만이 아니라 `RootComponent.GetChildren()` 전체를 순회)
    Stanchion 라이브러리 마스터 파일의 Point까지 삭제되는 사고가 날 수 있다 (실제 발생 이력 있음 — 저장 전 발견해서 복구).
  - 스코프를 정확히 잡아도(2절의 Tag diff로 신규 Member 파트만 대상), 그 Point들을 스윕 바디가
    참조하고 있어서 **삭제 시 Rail 형상 자체가 사라지는** 부작용이 있었다.
- **해법**: 삭제 대신 `pt.Blank();` (비파괴적 숨김)만 적용한다. 형상에 영향 없이 화면에서만 안 보이게 된다.

---

## 8. 일반 원칙 요약 (Frame3D 문서와 공통)

- 새로 생긴 오브젝트(컴포넌트/Line/Member)는 **리턴값을 직접 믿지 말고 전/후 스냅샷 diff**로 재확보한다.
  Tag는 Component 재획득에는 쓸 수 있지만, 좌표 기반 diff가 더 근본적으로 안전하다(Frame3D 문서 3절).
- `SetFormula(string)`류 Expression 필드(`StartLimit`, `EndLimit`, Datum Plane 오프셋 등)는
  `double` 대입이 아니라 **문자열 수식**으로 넣는다.
- StockData는 **2단계 프라이밍**(Type만 넣고 Update → Type+Size 넣고 Cache+Update)이 항상 필요하다.
- 라이브러리 등록 오류(`Structure Designer library registration error`)가 반복되면,
  세션 재시작형 버그(Preferences > Libraries 전환 등)를 의심하기 전에
  **`SectionReg.xlsx`의 Hidden 속성 누락처럼 파일시스템 레벨 원인**부터 확인한다
  (실제로 이 원인이었고, 네이티브 NX Handrail 피처에서도 동일하게 재현됨 — NXOpen 코드 문제가 아니었음).
