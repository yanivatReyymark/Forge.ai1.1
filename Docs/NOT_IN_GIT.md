# מה לא נמצא בגיט

מה קיים **רק על הדיסק המקומי** ולא יישרד אובדן של המחשב.
עודכן: 18-12-2026

---

# תקציר מנהלים

## המצב

הקומיט האחרון שנדחף ל‑GitHub הוא מ‑**15 באוגוסט 2026**. כל מה שנעשה מאז —
ייבוא והכנת שלוש הסביבות הפוטוגרמטריות בספטמבר, ותיקוני הפיזיקה, ההקפצה
והממשק בדצמבר — **לא חויב ולא גובה**. ארבעה חודשי עבודה בעותק אחד.

## למה זה לא נפתר פשוט בדחיפה לגיט

הפרויקט תופס 9.3 GB. GitHub **חוסם כל קובץ מעל 100 MiB** וממליץ על מאגר מתחת
ל‑1 GB. חמישה קבצים בפרויקט חורגים מהמגבלה הקשיחה — סצנת גבעת נילי 2.0
(243 MB) וארבעה מערכי טקסטורות MicroSplat (107 MB כל אחד). הם לא ניתנים
לדחיפה בשום תצורה, וברגע שייכנסו להיסטוריה הם יחסמו גם כל דחיפה עתידית.

## ההחלטה

**הפרדה בין האפליקציה לבין המפות.**

| | גודל | לאן |
|---|---|---|
| האפליקציה — קוד, פריפאבים, הגדרות, מודלי רכב | **2,013 MB** | מאגר גיט **חדש** |
| סביבות, מפות ונכסים נגזרים | **4,409 MB** | אחסון נפרד |
| כפילויות ונכסים שאינם בשימוש | 324 MB | ניתן לוותר |
| פלט בנייה, שאריות, נכסי Asset Store | 5,523 MB | ניתן לייצר מחדש |

זהו אותו עיקרון שכבר הופעל על `Modular Houses` — רק מורחב.

## מה כבר בוצע

- `.gitignore` מעודכן ומתועד שורה‑שורה
- ההיסטוריה הישנה **הועברה הצידה ולא נמחקה**: `.git_archive_2026-08-15`
  (3.37 GB, עדיין על הדיסק, הפיך לחלוטין)
- מאגר נקי אותחל, קומיט ראשון בוצע — `f415c39`, 41 קבצים

## מה פתוח

1. **הרצת `Docs/finish_clean_repo.ps1`** — ארבעה קומיטים נוספים. גיט מקומי,
   כי שלב דרך תיקייה ממופה נחנק.
2. **יצירת מאגר ריק ב‑GitHub** ודחיפה. המאגר הישן נשאר כארכיון.
3. **יעד לאחסון הנפרד — טרם נקבע.** זה הסעיף הקריטי: הסביבות
   עדיין בעותק אחד, ושום דבר שנעשה עד כה לא שינה זאת.

## הסיכון בשורה אחת

מתוך 10.3 GB שאינם מגובים, **4.4 GB הם נתונים שאובדנם הוא אובדן אמיתי** —
שלוש סביבות פוטוגרמטריות שעברו עיבוד, קימוט והכנה. כל השאר ניתן לייצר
או לייבא מחדש.

---
---

# המלאי המלא

## 1. סביבות ומפות — 4,409 MB

**זו הקטגוריה היחידה שאובדנה הוא נזק אמיתי.** אלה נתונים נגזרים: הם מיוצרים
מחבילות ה‑unitypackage של Realscape על ידי `Tools > RenderPipeline > Slim Scene`
ו‑`Tools > Scene > Prepare Imported Environment`. העיבוד ארך שעות והוריד את
טיוואן מ‑3,805 ל‑437 MB ואת עספיא מ‑8,940 ל‑1,151 MB.

| נתיב | MB | מקור לשחזור |
|---|---|---|
| `Assets/_Project/Extracted/Isfaia/` | 1,078 | Realscape → Slim Scene |
| `Assets/Maps/GivatNiliMapdata/` | 677 | Realscape (גבעת נילי) |
| `Assets/Resources/LandcoverDetails/` | 650 | Realscape — קלט לפייפליין הטרין |
| `Assets/SRP/HDRP/TerrainDemoScene_HDRP/` | 557 | דגימת טרין של Unity HDRP |
| `Assets/_Project/Extracted/Taiwan-1.14.0/` | 411 | Realscape → Slim Scene |
| `Assets/Scenes/givat_nili_11092026.unitypackage` | 360 | חבילת המקור של גבעת נילי 2.0 |
| `Assets/Scenes/GivatNili110926.unity` | 243 | מיוצר מה‑unitypackage |
| `Assets/_Project/Extracted/GivatNili090826/` | 95 | Realscape → Slim Scene |
| `Assets/_Project/Extracted/GivatNili110926/` | 86 | Realscape → Slim Scene |
| `Assets/Scenes/Isfaia.unity` | 75 | Realscape |
| `Assets/_Project/Extracted/GivatNili060826/` | 65 | Realscape → Slim Scene |
| `Assets/GivatNiliTilesTextures/` | 55 | Realscape |
| `Assets/Scenes/Taiwan-1.14.0.unity` | 27 | Realscape |
| `Assets/Scenes/GivatNili060826.unity` | 20 | סצנת הייחוס שממנה מועתק הרִיג |
| `Assets/Scenes/GivatNili090826.unity` | 12 | Realscape |

**`Assets/SRP` נמצא כאן ולא עם האפליקציה בכוונה.** בדקתי מי מפנה אליו: רק
`LandcoverDetails` והסצנות עצמן. אף נכס שנשאר במאגר לא נוגע בו, אז הוא נוסע
עם הסביבות. מי שמשחזר סביבה חייב לשחזר גם אותו.

**חמישה קבצים חורגים מהמגבלה הקשיחה של GitHub ולעולם לא יוכלו להידחף:**

```
242.6 MB  Assets/Scenes/GivatNili110926.unity
106.7 MB  Assets/Maps/GivatNiliMapdata/MicroSplatData/MicroSplatConfig_diff_tarray.asset
106.7 MB  Assets/Maps/GivatNiliMapdata/MicroSplatData/MicroSplatConfig_normSAO_tarray.asset
106.7 MB  Assets/Maps/GivatNiliMapdata/MicroSplatData/MicroSplatConfig 1_diff_tarray.asset
106.7 MB  Assets/Maps/GivatNiliMapdata/MicroSplatData/MicroSplatConfig 1_normSAO_tarray.asset
```

באף קובץ של **עספיא** אין חריגה.

---

## 2. נכסים שאינם בשימוש — 221 MB

נבדקו מול כל הפריפאבים, הסצנות והחומרים. אף נכס לא מפנה אליהם.

| נתיב | MB | הערה |
|---|---|---|
| `Assets/Abrams_M1/` | 158 | כפילות — `Assets/Abrams/` הוא שבשימוש, דרך `AbramsM1.prefab` |
| `Assets/LowPolyBradley/` | 63 | כפילות — `Assets/LowPoly_M2/` הוא שבשימוש, דרך `Bradley_M2.prefab` |

---

## 3. מתייתמים עם יציאת גבעת נילי — 103 MB

בשימוש **רק** על ידי סצנות גבעת נילי.

| נתיב | MB | מי מפנה אליו |
|---|---|---|
| `Assets/Road/` | 46 | `GivatNili060826`, `GivatNili090826` |
| `Assets/antenna/` | 32 | `GivatNili060826`, `GivatNili090826` |
| `Assets/Road gate/` | 15 | `GivatNili060826`, `GivatNili090826` |
| `Assets/ThermalBoxes/` | 10 | `GivatNili110926` בלבד |

> `ThermalBoxes` הוא מה ש‑`BoxesTemperatureBarUI` מחפש בסצנה לפי שם.
> בלעדיו הסליידר השני לא ימצא מה לשנות.

---

## 4. ניתן לייצר או לייבא מחדש — 5,523 MB

| נתיב | MB | שחזור |
|---|---|---|
| `Assets/Modular Houses/` | 3,232 | Unity Asset Store. סביבת placeholder |
| `Build/` | 2,058 | `Tools > Build > Build Windows`. מכיל גם בילד ישן בשם `Supermarket.exe` |
| `Oshkosh JLTV 3D model/` | 158 | הורדה גולמית. הנכס שבשימוש כבר מפורק ב‑`Assets/_Project/Models/JLTV/` |
| `Assets/_Recovery/` | 75 | שמירות חירום של Unity אחרי קריסה |
| `SensorsOutput/` | 0 | פלט הקלטות. ריק כרגע |

---

## 5. מה כן ייכנס למאגר הנקי — 2,013 MB

```
625 MB  Assets/_Project      סקריפטים, עורך, פריפאבים, חומרים, הגדרות, שיידרים
593 MB  Packages             HDRP מוטמע 331 · MicroSplat 206 · URP מוטמע 58
229 MB  Assets/RTS_24        מודל המשאית
213 MB  Assets/Abrams
124 MB  Forge-ai-mockup      עיצובי ממשק
 75 MB  Assets/LowPoly_M2
 45 MB  Assets/Ros2ForUnity
 41 MB  Assets/Ezereal Assets
 37 MB  SensorShots
 31 MB  שאר (TextMesh Pro, Reyymark/LiDAR, MicrosplatFeatures, ProjectSettings, Docs)
```

URP מוטמעת ולא מוסרת כי ה‑patch של נכס ה‑LiDAR יושב בתוכה.

---

## 6. מצב המאגר כרגע

```
.git                      מאגר חדש, קומיט אחד (f415c39), 41 קבצים, ללא remote
.git_archive_2026-08-15   ההיסטוריה הישנה, 3.37 GB, על הדיסק ולא במעקב
GitHub                    yanivatReyymark/Forge.ai, עדיין עם הקומיט מאוגוסט
```

ההיסטוריה הישנה נשמרה ולא נמחקה: היא הכילה `GivatNili060826.unity` במשקל
99.3 MB — מגה־בייט אחד מתחת לחסימה — טקסטורות רחפנים של 64 MB ו‑`RTS_24/PSD`
של 58.6 MB. להחזיר אותה: לשנות שם חזרה ל‑`.git`.

**הערה חשובה:** הוספה ל‑`.gitignore` אינה מוחקת היסטוריה. זו בדיוק הסיבה
שנבחר מאגר חדש ולא ניקוי של הקיים.

---

## 7. סיכום מספרי

| קטגוריה | MB | אובדן = נזק |
|---|---|---|
| סביבות ומפות | 4,409 | **כן** |
| לא בשימוש | 221 | לא |
| מתייתמים עם גבעת נילי | 103 | לא |
| ניתן לייצר/לייבא מחדש | 5,523 | לא |
| **סה"כ לא מגובה** | **10,256** | |
| למאגר הנקי | 2,013 | — |
