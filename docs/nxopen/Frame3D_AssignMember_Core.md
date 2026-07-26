# NX Open — Frame3D 선 생성 + AssignMember 단면 부여 코어 정리

`Frame3DCore.cs` (V-Ladder 자동모델링 템플릿)에서 뽑아낸 재사용 패턴 모음.
다음에 다른 구조물(사다리 외 프레임)을 만들 때 이 문서만 보고 뼈대를 다시 짤 수 있도록 정리.

---

## 1. 타입 이름 함정 (빌드 에러의 원인)

NX Open의 클래스명과, 그 클래스를 만들어주는 팩토리 메서드명이 **대소문자가 다르다.**

```csharp
// 클래스 이름 : Frame3D, Frame3DManager, Frame3DBuilder  (대문자 D)
// 생성 메서드 : CreateStructureDesignFrame3dBuilder(...) (소문자 d)

Frame3DBuilder fb = wp.Features.StructureDesignCollection
                      .CreateStructureDesignFrame3dBuilder(frame);
```

`Frame3dBuilder`(소문자 d)로 타입을 선언하면 CS0246 발생. **`var`로 받으면 이 함정 자체를 피할 수 있다.**

```csharp
var fb = wp.Features.StructureDesignCollection.CreateStructureDesignFrame3dBuilder(frame);
```

---

## 2. Frame3DManager 흐름 — 선(Line) 그리기 세션

Frame3D 빌더를 쓰기 전/후로 매니저 상태를 잡아줘야 UI 없이도 동작한다.

```csharp
ses.Frame3DManager.Enter();                                  // 세션 시작 (한 번)

ses.Frame3DManager.ActiveCommand = Frame3DManager.CommandTypes.Frame3D;
var fb = wp.Features.StructureDesignCollection
          .CreateStructureDesignFrame3dBuilder(frame);        // frame = 이전 Commit 결과 (없으면 null)
ses.Frame3DManager.SetActiveBuilder(fb);                      // 이거 빠뜨리면 draw 무반응

fb.ExecuteLinearDrawOperation(
    new TaggedObject[] { startObj },   // 시작 앵커 (Point 또는 Line)
    new TaggedObject[] { null },       // 방향 보조 앵커 (안 쓰면 null)
    dir, len,                          // Vector3d 방향, 길이
    hintPos,                           // 대략적 목표 좌표 (정밀 불필요, 판별용)
    DRAW_ARG6, DRAW_ARG7);              // 저널 유래 매직넘버 (의미 미확정)

frame = (Frame3D)fb.Commit();          // ★ 반환 피처를 반드시 변수에 보관 — 다음 Draw의 입력이 됨

fb.DeleteCurrentOperation();           // 빌더 내부 임시 오퍼레이션 정리
ses.Frame3DManager.ClearCachedGeometry();
ses.Frame3DManager.ActiveCommand = Frame3DManager.CommandTypes.None;
ses.Frame3DManager.DeleteActiveBuilder();
```

**핵심 순서**: `SetActiveBuilder` → `ExecuteLinearDrawOperation` → `Commit` → `DeleteCurrentOperation` → `ClearCachedGeometry` → `ActiveCommand = None` → `DeleteActiveBuilder`. 하나라도 순서가 바뀌거나 빠지면 다음 Draw 호출이 씹히거나 잔여 상태가 남는다.

### 선 삭제도 같은 Builder로

```csharp
var fb = wp.Features.StructureDesignCollection.CreateStructureDesignFrame3dBuilder(frame);
try
{
    fb.InPreview = true;
    fb.DeleteObjects(new TaggedObject[] { target });
    frame = (Frame3D)fb.Commit();
}
finally { fb.Destroy(); }
```

---

## 3. "새로 생긴 Line 찾기" 패턴 (좌표 스냅샷)

Frame3D API는 생성된 Line을 직접 리턴하지 않는다. → **그리기 전/후로 전체 Line 좌표를 스냅샷 떠서 diff**.

```csharp
static string Key(Line l) => string.Format("{0:F1},{1:F1},{2:F1}|{3:F1},{4:F1},{5:F1}",
    l.StartPoint.X, l.StartPoint.Y, l.StartPoint.Z, l.EndPoint.X, l.EndPoint.Y, l.EndPoint.Z);

HashSet<string> before = Snapshot();     // Draw 전
// ... ExecuteLinearDrawOperation + Commit ...
Line created = FindNewLine(before);      // before에 없는 Key를 가진 Line = 새로 생긴 것
```

**왜 Tag가 아니라 좌표로 비교하는가**: Commit 시 내부 Tag가 바뀔 수 있어서 Tag 비교는 신뢰 불가. 좌표(F1 반올림)는 유지되므로 서명(signature)으로 쓴다.

---

## 4. 좌표 처리 — Datum 상대, 절대 오프셋

```csharp
Point datum = FindDatumOrigin(wp);      // DatumCsys 피처에서 "POINT 1" 서브객체 조회
Point3d org = datum.Coordinates;

Line leftRail = Draw(datum, new Vector3d(0,0,-1), FRAME_LEN, "좌측 레일");
```

- 모든 시작점을 **Datum 기준**으로 잡아서, Datum이 원점(0,0,0)이 아니어도 동작.
- 반복 요소(Step)는 **이전 Step에 이어붙이지 않고, 첫 Step 기준 절대 오프셋**으로 생성 → 부동소수 오차 누적 방지.

```csharp
Line step1 = Draw(topCross, new Vector3d(0,0,-1), D2, "Step 1");
for (int i = 1; i < stepCount; i++)
    steps.Add(Draw(step1, new Vector3d(0,0,-1), PITCH * i, "Step " + (i+1)));
```

---

## 5. AssignMember — 선에 단면(Section) 입히기

### 5.1 빌더 생성/해제 (try-finally 필수)

```csharp
var amb = wp.Features.StructureDesignCollection
            .CreateStructureDesignAssignMemberBuilder(null);   // null = 신규 부재
try
{
    amb.InitFrameMemberBuilder();
    // ... 아래 단계 ...
    amb.Commit();
}
finally { amb.Destroy(); }   // Commit이 예외를 던져도 반드시 해제 (누수 방지)
```

### 5.2 단면 지정 — 순서가 전부다 (2단계 프라이밍)

```csharp
// [1차] 타입만 넣고 룰 갱신 → 사이즈 목록 등 로드
amb.StockData.SetSectionType(secType);
amb.StockData.SetSectionSubType1("");
amb.StockData.SetSectionSubType2("");
amb.StockData.UpdateParametersUsingRules();

// [2차] 같은 타입 재적용 + Size까지 지정
amb.StockData.SetSectionType(secType);
amb.StockData.SetSectionSubType1("");
amb.StockData.SetSectionSubType2("");
amb.StockData.EditPrimaryParameter("Size", size);
amb.StockData.CacheSpreadsheetData();
amb.StockData.UpdateParametersUsingRules();
```

한 번만 호출하면 Size 파라미터가 로드되지 않은 상태라 무시되거나 예외가 난다 (UI가 뒤에서 두 번 왕복하는 것과 동일).

### 5.3 대상 곡선 지정 — SelectionIntentRule 컬렉터 패턴

```csharp
amb.PathGeometry.SetAllowedEntityTypes(Section.AllowTypes.OnlyCurves);

var opts = wp.ScRuleFactory.CreateRuleOptions();
opts.SetSelectedFromInactive(false);

var curves = lines.ToArray();  // IBaseCurve[]
var rule = wp.ScRuleFactory.CreateRuleBaseCurveDumb(curves, opts);  // Dumb = 정적 목록(추후 변경 안 따라감)
opts.Dispose();

amb.PathGeometry.AllowSelfIntersection(true);
amb.PathGeometry.AllowDegenerateCurves(false);
amb.PathGeometry.AddToSection(
    new SelectionIntentRule[] { rule },
    lines[0],                 // seed curve
    null, null,                // start/end connector
    Mid(lines[0]),             // help point (정밀도 무관, 판별용)
    Section.Mode.Create,
    false);
```

### 5.4 정렬 & 회전

```csharp
amb.StartLimit.Value = 0.0;     // 선 끝에서 연장 없음
amb.EndLimit.Value = 0.0;

amb.AlternateOrigin = ORIGIN_CENTER;      // 정렬 기준점 인덱스 (4 = 단면 중심)
amb.MoveOrigins(0, ORIGIN_CENTER);
amb.RotateAngle.SetFormula(rotDeg);       // ★ double 아님 — 문자열 수식으로 받음 ("90", "45")
amb.PopulateSketchInfo(false);

amb.Commit();
```

**주의**: `RotateAngle`은 Expression 객체라 `SetFormula(string)`으로 넣는다. `= 90.0` 식으로 대입 불가.

### 5.5 한 번의 AssignMember 호출 = 동일 단면/회전인 선들만

레일(Flat Bar, 90°)과 Step(Square Solid, 45°)처럼 단면/회전이 다르면 **호출을 분리**해야 한다.

```csharp
AssignMember(rails, SEC_RAIL, SIZE_RAIL, ROT_RAIL, "Side Frame");
AssignMember(steps, SEC_STEP, SIZE_STEP, ROT_STEP, "Step");
```

---

## 6. 안전장치 패턴

| 패턴 | 코드 | 이유 |
|---|---|---|
| Undo Mark | `ses.SetUndoMark(...)` → 예외 시 `ses.UndoToMark(mark, null)` | 중간 실패해도 부분 생성물이 남지 않게 |
| Work/Display 파트 일치 확인 | `if (wp.Tag != ses.Parts.Display.Tag) throw ...` | 다른 파트 활성 상태에서 잘못 그리는 것 방지 |
| 임시 선 삭제 실패 → 예외 승격 | `DeleteLine()` 실패 시 catch 없이 전파 | 임시 크로스가 남으면 이후 Step이 잘못된 부재로 굳어버림 |
| 개수 검증 | `if (rails.Count != 2) throw ...` | 은근슬쩍 개수 어긋난 채로 다음 단계(AssignMember) 진행되는 것 방지 |
| Builder는 항상 `finally`에서 `Destroy()` | `try { ... amb.Commit(); } finally { amb.Destroy(); }` | Commit 실패해도 NX 내부 빌더 리소스 누수 방지 |

---

## 7. 전체 흐름 요약

```
SetUndoMark
  └─ Work/Display 파트 확인
  └─ Datum 원점 조회 (FindDatumOrigin)
  └─ Frame3DManager.Enter()
       └─ Draw() × N  →  각 호출마다 Snapshot → ExecuteLinearDrawOperation → Commit → FindNewLine
       └─ DeleteLine() (임시 보조선 정리)
  └─ 개수 검증
  └─ AssignMember() × (단면 종류 수만큼)
       └─ InitFrameMemberBuilder
       └─ StockData 2단계 프라이밍 (Type→Update, Type+Size→Cache→Update)
       └─ PathGeometry (SelectionIntentRule로 곡선 묶기)
       └─ 정렬/회전 (AlternateOrigin, MoveOrigins, RotateAngle.SetFormula)
       └─ Commit → finally Destroy
예외 시 UndoToMark
finally Cleanup (ActiveCommand=None, DeleteActiveBuilder) — ListingWindow는 닫지 않음(로그 확인용)
```
