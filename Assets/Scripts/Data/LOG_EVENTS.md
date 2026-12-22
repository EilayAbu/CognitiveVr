# אירועי לוג חדשים ומעודכנים

כל השורות נכתבות ל-`*_events.csv` (קטגוריה `task`), חוץ מ-`gaze_merged` שנכתבת ל-`*_gaze.csv`.
`details` הוא רשימת `key=value` מופרדת ב-`|`. זמנים: `t_logger_s` מתחילת הלוגר, `t_session_s` מלחיצת Start.

## גייז – איחוד מבטים (`GazeObjectTracker`)
| event | object | value | details |
|---|---|---|---|
| `gaze_merged` | האובייקט | משך כולל מתחילת המבט הראשון עד סוף האחרון (כולל ההצצות הצידה) | `on_target_s` זמן בפועל על האובייקט · `away_s` זמן ההצצות · `segments` כמה מבטים אוחדו · `start_at_s` (t_logger) · `interrupted_by` על מה הציץ בינתיים (`;`) |

- מבטים על אותו אובייקט שהפער ביניהם ≤ `Merge Gap Seconds` (3 שנ') מאוחדים. השורות הגולמיות `gaze_enter`/`gaze_exit` נשארות.
- נכתבת רק כשאוחדו 2+ מבטים.
- ב-`dwell_total` נוסף `merged_looks=`, וב-JSON (`items[]`) נוסף `mergedLookCount`.

- **דלת:** מבט על `DoorFrameLeft` / `DoorFrameRight` / `DoorFrameTop` נרשם כ-`Door`, ומעבר בין הדלת למשקוף לא קוטע את המבט.
- **הוסר:** `Puerta_alta` / `Puerta_baja` (הדלת העליונה והתחתונה של המקרר) לא נכתבות יותר לנתונים.

- **שלט (חדש):** מבט על השלט שביד (`ControllerGrabLocation`) נרשם כ-`PlayerHand`, כמו מבט על היד.

## תחילת הסשן (`ExperimentDataManager`)
- **`session_start` (עודכן):** נוספו `read_threshold_s` (כמה שניות צפייה נחשבות קריאת הודעה) ו-`read_method`. הסף ניתן לשינוי ב-`PhoneGazeOverride` ← `Read Threshold Seconds`.

## דלת הכניסה (`ExperimentDataManager`)
| event | object | value | details |
|---|---|---|---|
| `door_opened` (חדש) | Door | מספר הפתיחה | בכל פתיחה (מעל 30°), לשכן או ליציאה · `open_number` |
| `door_closed` (חדש) | Door | שניות שהדלת הייתה פתוחה | כשהדלת חוזרת לפחות מ-5° · `open_number` · `open_s` |

- נרשם רק אחרי Start. `guide_door_opened` ממשיכה להיכתב רק בביקור השכן.
- יציאה כשהדלת נשארה פתוחה: אין שורת `door_closed`.

## משימת התיק (`ExperimentDataManager`)
| event | object | value | details |
|---|---|---|---|
| `bag_items` (חדש, category=`backpack`) | Bag | כמה פריטים בתיק | נכתבת מיד אחרי כל `item_in` / `item_out` · רשימת **כל** הפריטים שבתיק אחרי השינוי, לפי סדר ההכנסה, למשל `Wallet, Key_2, Medicine`. תיק ריק: `empty` |
| `bag_task_complete` (חדש) | BagTask | t_logger | נכתבת פעם אחת, כשכל הפריטים הנדרשים נמצאים בתיק באותו זמן · `items` · `last_item` · `t_session_s` · `needed` (`;`) |

- **הפריטים הנדרשים:** כל אובייקט עם `Bag Collection Measurement` מסומן ב-`ItemUsageTracker`.
| `bag_at_plan_change` (חדש, `PhoneSessionEventBridge`) | Bag | כמה פריטים בתיק | נכתבת פעם אחת, ברגע שהודעת שינוי התוכנית מגיעה · `tablet_in_bag=0/1` · `laptop_in_bag=0/1` · `to_do` מה נשאר לעשות: `add_tablet;remove_laptop` / `add_tablet` / `remove_laptop` / `none` · `items` · `item_list` (`;`) |

- **מצב התיק בהודעה ב-JSON** (`phoneMessages`): `tabletInBagAtPlanChange`, `laptopInBagAtPlanChange` (1/0, -1 = ההודעה לא הגיעה), `toDoAtPlanChange`, `bagItemsAtPlanChange`.
- **ב-JSON** (`bagTask`): `completed`, `completedAt`, `completedAtSession`, `neededItems`, `missingAtEnd`.

## טלפון – קריאת הודעה (`PhoneSessionEventBridge`)
| event | object | value | details |
|---|---|---|---|
| `phone_msg_read` | BossSmsMessage / WeatherAlertMessage | שניות צפייה בטלפון בזמן שההודעה פתוחה | `threshold_s` · `method` · `head_pitch_deg` הטיית הראש ברגע הקריאה · `watch_pitch_avg_deg` ממוצע ההטיה בזמן הצפייה · `angle_deg` · `dist_m` · `since_open_s` · `since_arrival_s` · `t_session_s` |
| `phone_msg_closed` (עודכן) | | | נוסף `gaze_while_open_s` (בפתיחה הזו) · `watch_pitch_avg_deg` (רק אם הייתה צפייה) · `read=0/1` |
| `phone_msg_never_read` | | סה"כ שניות צפייה בזמן פתיחה | `opened=0/1` · `gaze_while_open_s` · `threshold_s` · `method` (נכתבת בסוף הסשן) |

- **מתי נחשב "נקרא" (חדש, `PhoneGazeOverride` על `Phone/Screenphone`):** הטלפון נמצא עד 30° מכיוון הראש ועד 1 מ' ממנו, בזמן שההודעה פתוחה, במשך 1 שנ' מצטברת. לא צריך שקרן המבט יפגע בטלפון. `method=head_angle`.
- **הטיית ראש:** `head_pitch_deg` / `watch_pitch_avg_deg` במעלות, חיובי = מסתכל למטה. כך אפשר להחיל את הספים של הצוות (למשל 50–56° + 3.5 שנ' = קריאה, 26–30° + 1 שנ' = הצצה).
- **הגדרות:** ב-`PhoneGazeOverride`: `Max Angle Degrees` (30), `Max Distance` (1), `Read Threshold Seconds` (1). כיבוי הקומפוננטה מחזיר לשיטה הישנה (`method=gaze_ray`: ה-gaze tracker על `Phone` / `Phone Gaze`, סף 1.5 שנ').
- **ב-JSON:** בכל הודעה: `gazeWhileOpenSeconds`, `read`, `readAt`, `readAtSession`, ונוספו `readMethod`, `headPitchAtReadDegrees`, `watchPitchAvgDegrees`.

## מטריה מול התראת הגשם (`PhoneSessionEventBridge`)
| event | object | value | details |
|---|---|---|---|
| `umbrella_at_rain_alert` | umbrella | 1 = כבר בתיק כשההתראה הגיעה, 0 = לא | `in_bag` · `rain_alert_t_session_s` |
| `umbrella_bagged_after_rain` | umbrella | שניות מההתראה | `since_rain_alert_s` · `was_in_bag_at_alert` |

- **ב-JSON** (`phoneMessages`): `rainAlertAtSession`, `umbrellaInBagBeforeRain` (1/0/-1), `umbrellaBaggedAfterRainSeconds`.

## קופסת טוסט בתיק (`LunchBoxDataBridge`)
| event | object | value | details |
|---|---|---|---|
| `lunchbox_in_bag` | LunchBox | 1 = עם טוסט, 0 = ריקה | `has_toast` · `toast_state` (מצב הטוסטר כשהטוסט נסגר בקופסה: Ready/Overcooked/Burnt) · `cook_s` · `in_count` |
| `lunchbox_out_of_bag` | LunchBox | | `has_toast` |
| `box_sealed` (עודכן) | | | נוסף `toast_state` · `cook_s` |

## טוסטר – סדר הפעלה (`ToasterDataBridge`)
| event | value | details |
|---|---|---|
| `toaster_power` (עודכן) | | נוסף `toast_inside=0/1` · `state` |
| `toaster_tried_to_activate` (תוקן) | מספר ניסיון | קצה אצבע נגע בכפתור והתרומם, והחשמל לא השתנה · `attempt` · `press_depth_pct` כמה עמוק הגיעה האצבע · `press_s` משך הנגיעה · `power_on` (1 = הטוסטר כבר דלק) · `toast_inside` · `state`. כל נגיעה נפרדת נספרת, גם הקשה מהירה; האצבע צריכה להתרחק כ-1 ס"מ בין נגיעה לנגיעה. רק אחרי Start. לחיצה שהחליפה את החשמל לא נספרת כאן (יש לה שורת `toaster_power`) |
| `toast_inserted` / `toast_removed` (תוקן) | | נוסף `power_on=0/1`. הטוסט נחשב בחוץ רק אחרי 0.2 שנ' רצופות מחוץ לטוסטר, ולכן `toast_removed` ו-`toaster_done` נכתבות 0.2 שנ' אחרי היציאה. רעידה בקצה לא נספרת כהוצאה והכנסה; החזרה אמיתית כן |
| `toaster_cooking_started` | | `order=power_first` (הטוסטר דלק ריק לפני שהטוסט נכנס) / `toast_first` · `empty_run_s` כמה זמן דלק ריק · `since_power_on_s` · `since_toast_in_s` |
| `toaster_state` במעבר ל-Ready (עודכן) | | נוסף `cook_s` (צריך להיות ≈60 = Cook Time) · `wall_s` (ההפרש = זמן שהבישול הושהה) |

- **`failedPressCount` בריצות קודמות:** נשאר 0 גם כשהיו נגיעות, כי נספרה תנועת הכפתור, והכפתור לא זז כשהוא לא מקבל את האצבע.
- **טוסט שהוחזר לטוסטר אחרי `toaster_done` (חדש ב-JSON):** `burnSeverity` / `totalCookSeconds` הם התוצאה בהוצאה הראשונה. `finalBurnSeverity` / `finalCookSeconds` הם מצב הטוסט בסוף (למשל `Overcooked` בהוצאה, `Burnt` בסוף). בקובץ האירועים: `toast_state` בשורת `box_sealed`.
- **עשן (תוקן):** נכבה כשמכבים את הטוסטר, וחוזר אם מדליקים שוב כשהטוסט בפנים.
- **`toaster_done` (תוקן):** נכתבת בפעם הראשונה שמוציאים טוסט מוכן: `severity=Perfect` (60–120 שנ'), `Overcooked` (120–180 שנ'), `Burnt` (מעל 180 שנ'). בריצות קודמות לא נכתבה שורה להוצאה במצב `Overcooked`. אם מחזירים את הטוסט אחר כך, התוצאה לא משתנה.
- **ב-JSON** (`toasterTask`): `cookingOrder`, `emptyRunSeconds`, `failedPressCount`, `firstFailedPressAt`.
- **התנהגות:** הבישול מתחיל כשהטוסט בפנים, המכסה סגור והחשמל דלוק. אחרי שהתחיל הוא נספר כל עוד הטוסט בפנים והחשמל דלוק, גם אם המכסה פתוח. אם מוציאים ומחזירים את הטוסט הוא ממשיך מאותה נקודה. 60 השניות נספרות מרגע שכל השלושה מתקיימים, ולא מרגע הדלקת הטוסטר.

## גשם / חלון (`WindowPuddleTaskBridge`)
- **שדה חדש `since_rain_alert_s`:** נוסף ל-`rain_task_start`, `rain_task_window_opened`, `rain_task_first_action`, `rain_task_window_closed`, `rain_task_puddle_cleaned`, `rain_task_complete`.
- **ב-`rain_task_start`:** הערך צריך להיות ≈30, כי זה ה-OpenDelay של החלון אחרי ההתראה.
- **ניגוב שלולית (תוקן):** `puddle_wipe` נספר רק כשהמגב מוחזק ביד. לפני כן מגב שעמד במקום שבו השלולית מופיעה יכול היה להיספר כניגוב, ולכן `puddleStartedAt`, `timeToCleanPuddle`, `wipeCount` בריצות קודמות עלולים להיות שגויים.
- **ב-JSON** (`windowPuddleTask`): `rainAlertAt`, `taskStartSinceRainAlert`, `windowOpenedSinceRainAlert`, `windowClosedSinceRainAlert`.

## משימת המפתח (`KeyTaskBridge`)
| event | value | details |
|---|---|---|
| `key_first_seen` (עודכן) | t_logger | `distance_m` – המבט הראשון על המפתח |
| `key_hint_countdown_started` (עודכן) | t_logger | **ספירת הרמזים מתחילה כאן, פעם אחת בלבד בסשן**, לפי מה שקרה קודם: `source=gaze` (ראו את המפתח) או `source=reach` (יד נכנסה ל-`KeyReachZone`, או הורמה מעל הראש מתחת לאזור) · `hand=` (רק ב-reach) · `hint_delay_s`. בריצות קודמות השורה נכתבה רק ב-reach |
| `key_hint_started` (היה `key_hint_glow_on`) | t_logger | `hint=glow` · `source` · `since_countdown_s` · `since_first_seen_s` |
| `key_hint_glow_shown` (חדש) | t_logger | הפעם הראשונה שקו המתאר של חפץ נדלק בפועל (שורה אחת לכל חפץ) · `obj=` סולם / מגב / מטריה · `lit_by=gaze` (הראש פנה אליו) / `slide` (הסולם רעד או זחל) · `angle_deg` · `dist_m` · `since_hint_start_s`. אין שורה לחפץ = הזוהר שלו לא נראה |
| `key_hint_ladder_nudge` (עודכן) | מספר נדנוד | `nudge` · `dist_to_snap_m` מרחק הסולם מנקודת ההצמדה · `planned_inch_m` כמה הוא אמור לזוז · `since_hint_start_s` |
| `key_hint_ladder_inched` (חדש) | מטרים שזז | אחרי הנדנוד הסולם זוחל לאט לכיוון אזור ההצמדה (`ChairSnapZone`), חצי מהמרחק, ב-8 צעדים קטנים · `moved_m` · `left_m` כמה נשאר · `stopped=done/held/blocked/cancelled` (נתפס / נתקע במכשול / הרמזים נעצרו) · `nudge` · `since_hint_start_s` |
| `key_hint_ladder_nudge_skipped` | נדנודים עד כה | נדנוד מתוזמן שלא קרה (הסולם מוחזק או זז) · `skipped` · `since_hint_start_s` |
| `key_reach_attempt` (עודכן) | מספר ניסיון | `obj=` מה נכנס לאזור (יד או כל אובייקט פיזיקלי: מטריה, מגב, סולם…; היה `hand=`). יד שמורמת מעל הראש מתחת לאזור (עד 25 ס"מ מהצדדים) נספרת גם · `attempt` · `in_ladder_zone`. **עמודת `initiative_measurment` = `true`** בשורה הזו (רק בה, לא בשאר שורות המפתח). ניסיונות לפני לחיצת Start לא נרשמים בכלל |
| `key_task_solved` (נוקה) | t_logger | ראו למטה |

**שינוי שמות (כיסא / שרפרף → סולם):** בקבצים מריצות קודמות השמות הישנים: `key_hint_chair_*`, `stool_visits`, `in_stool_zone`, `after_stool_zone`, `first_attempt=stool`, וב-JSON `triedStool`, `stoolZoneEnterCount`, `firstStoolZoneEnterAt`, `totalStoolZoneSeconds`, `stoolStandableCount`, `chairNudgeCount`, `chairNudgeSkippedCount`, `chairInchedMeters`, `chairDistanceToSnapAfterInch`. עכשיו בכולם `ladder` / `Ladder`.

**מה עוצר את הרמזים (תוקן):** רק שימוש אמיתי כדי להגיע למפתח, אחרי Start. שורת `key_hints_stopped` עם `glows_shown=yes/no` (האם שלב הזוהר התחיל) ועם `reason=`:
- `tool_at_key:umbrella` / `tool_at_key:mop` – המטרייה או המגב הוכנסו לאזור שליד המפתח (`KeyReachZone`).
- `ladder_in_place` – הסולם עומד באזור ההצמדה מתחת למפתח (`ChairSnapZone`).
- `solved` – המפתח הושג.

הרמה של הסולם, המטרייה או המגב (גם לתיק) לא עוצרת כלום. בריצות עד 17.12.2026 הרמה של כל אחד מהם ביטלה את כל הרמזים (`reason=grabbed:...`), גם לפני שהתחילו, ואחריה גם `key_first_seen` לא נכתבה.

שדות `key_task_solved`:
- **`method` (תוקן):** איך נפתרה המשימה: `ladder` (המפתח נלקח ביד כשהשחקן ליד הסולם, ראו "ביקור בסולם") / `hand` (נלקח ביד בלי סולם) / `umbrella` / `mop`. בריצות מ-17.12.2026 כל לקיחה ביד נרשמה כ-`ladder`: עם `ladder_visits=0` הכוונה ל-`hand`.
- **`solve_s`:** זמן הפתרון מתחילת הסשן (t_session).
- **`since_first_seen_s`:** כמה זמן עבר מהמבט הראשון על המפתח ועד הפתרון.
- **`first_attempt`:** מה ניסה קודם: `ladder` (היה `stool`) / `reach` / `umbrella` / `mop`.
- **`reach_attempts`:** כמה פעמים משהו נכנס לאזור סביב המפתח.
- **`ladder_visits`:** כמה ביקורים היו בנקודת הסולם כשהסולם שם (ראו "ביקור בסולם").
- **`slow_hits`:** מכות בכלי שהיו איטיות מדי להפיל את המפתח.
- **הוסר:** `tool` (מעולם לא התמלא).

**הוסרו השורות לכל ביקור באזור הסולם:** `key_stool_zone_enter`, `key_stool_zone_exit`, `key_stool_standable`. נשארת רק הספירה: `ladder_visits` למעלה, וב-JSON `ladderZoneEnterCount`, `totalLadderZoneSeconds`, `ladderStandableCount`. ביקורים לפני לחיצת Start (בזמן ההוראות) לא נספרים, ולכן גם לא נרשמים כ-`first_attempt=ladder`.

### ביקור בסולם (הגדרה מעודכנת)
ביקור נספר רק כשכל אלה מתקיימים:
- **הראש** בתוך קופסת האזור (`chair&keymission/zone`) או עד 10 ס"מ ממנה, במישור האופקי. קפסולת השחקן לא נוספת.
- **הסולם עצמו** נמצא שם, באותו מרחק.
- אחרי Start ולפני שהמפתח נפתר.

הביקור נגמר כשהראש או הסולם מתרחקים יותר מ-20 ס"מ. השוליים ניתנים לשינוי ב-`KeyTaskBridge` (`Visit Enter Margin` / `Visit Exit Margin`).

משפיע על: `ladder_visits`, `ladderZoneEnterCount`, `totalLadderZoneSeconds`, `ladderStandableCount`, `triedLadder`, `first_attempt=ladder`, `in_ladder_zone`, `after_ladder_zone`. עמידה מתחת למדף בלי סולם לא נספרת (הושטת יד עדיין נרשמת ב-`key_reach_attempt`).

**נתונים מריצות קודמות לא ניתנים להשוואה:** אז נספרה כל כניסה של קפסולת השחקן לאזור, גם בלי סולם, גם ליד הטוסטר וגם אחרי הפתרון.

אזור המבט במפתח הורחב ל-20° כניסה / 26° יציאה (`chair&keymission.prefab`, `DelayedGazeGlow`).

- **זהירות רמז:** הסולם והמגב מקבלים עכשיו אותה זהירות כמו המטריה (GazeGlow + Outline על האובייקט עצמו). הזהירות נראית רק כשמסתכלים לכיוון האובייקט (עד 20°).
- **זחילת הסולם:** הגדרות ב-`ChairNudge` (על Ladder): `Inch Fraction` (0.5), `Inch Steps` (8), `Inch Step Seconds` (0.4), `Inch Pause Seconds` (0.3). כל צעד נבדק מול מכשולים, והרצפה וטריגרים לא נחשבים. כל נדנוד נוסף מזיז חצי מהמרחק שנשאר.
- **זוהר הסולם (תוקן):** נדלק כשהראש פונה למרכז הסולם (לא לנקודה על הרצפה), ונשאר דלוק בכל זמן הרעידה והזחילה גם אם לא מסתכלים עליו.
- **ב-JSON** (`keyTask`): `ladderInchedMeters`, `ladderDistanceToSnapAfterInch`.
- **שדות מטריה ב-JSON (תוקן):** `usedUmbrella`, `triedUmbrella`, `umbrellaKnockSpeed`, `umbrellaSlowHitCount` מתמלאים רק מהמטריה. לכל כלי (כולל המגב): `knockTool`, `knockSpeed`, `slowHitCount`. בריצות קודמות גם המגב סימן את שדות המטריה.

## יציאה (`SessionEndTrigger`)
אפשר לצאת בכל זמן, עם תיק או בלי. ההחלטה לפי מיקום **הראש** ביחס לקופסת הדלת (EndSessionTrigger), והגובה לא נבדק.

| event | value | details |
|---|---|---|
| `exit_pre_zone_enter` | מספר ביקור | נכנס לאזור הדלת (לפני היציאה האמיתית) · `visit` · `backpack_taken` · `backpack_dist_m` · `items` |
| `exit_pre_zone_return` | שניות באזור | חזר פנימה לבית ("נזכר במשהו") · `visit` · `time_in_zone_s` · `returns` |
| `exit_complete` | פריטים בתיק | `backpack_taken=0/1` (התיק מוחזק ביד, או עד 1.5 מ' מהראש) · `backpack_dist_m` · `items` · `item_list` · `pre_zone_visits` · `pre_zone_returns` · `time_in_pre_zone_s` |
| `exit_timeout` | פריטים בתיק | הזמן נגמר (540 שנ'). אותם שדות + `in_pre_zone` |
| `planned_end_reached` (קטגוריה `session`) | שניות מ-Start | סימון בלבד: עברו 420 שנ' (הסיום המתוכנן). הסשן והלוג ממשיכים עד 540 · `planned_end_s` · `auto_end_at_s`. לא נכתבת אם המשתתף כבר יצא |

- **צלילים אחרי היציאה:** ביציאה או בסוף הזמן כל צלילי התרחיש מושתקים (טלפון, דלת, שכן, חלון, הוראות, רקע). רק הקול של הסיום נשמע. שאר התרחיש ממשיך לרוץ ולא נרשם.
- **הוסר:** `exit_denied`. אין יותר תנאי של 5 פריטים.
- **ב-JSON:** בלוק `exit` חדש, עם `how`, `backpackTaken`, `backpackDistanceMeters`, `itemsInBackpack`, `preZoneVisits`, `preZoneReturns`, `atSessionSeconds`.
- **`endReason`:** `in_progress` = הסשן לא הסתיים (הסיכום נשמר באמצע, למשל כשהמשקף נרדם) / `exit_player` (היה `exit_with_backpack`) / `simulation_timeout` / `manual`.
- **משך הלוג:** `SessionDuration` ב-MainScene שונה מ-420 ל-545. הלוג נשאר פתוח עד הסיום ב-540, ו-545 הוא רק גיבוי.

## נפילת חפץ (`ItemUsageTracker`)
| event (קטגוריה `interaction`) | value | details |
|---|---|---|
| `item_dropped` (תוקן) | מהירות הנפילה המרבית (מ'/ש') | `surface` · `speed_ms` · `fall_m` כמה מרכז החפץ ירד מרגע העזיבה · `since_release_s` · `drop_number` |

- **מתי נספרת נפילה:** החפץ נעזב מהיד, מרכזו ירד לפחות 10 ס"מ (`Min Fall Height`) והוא נחת על הרצפה. פעם אחת לכל עזיבה.
- חפץ גבוה שנעזב כשהוא כבר נוגע ברצפה ואז התהפך (מגב, סולם) נספר. הנחה עדינה לא נספרת.
- אין שורה כשהחפץ מוחזק, ולכן `still_held` הוסר. בריצות קודמות יש להתעלם משורות עם `still_held=1`.

## נגיעה – hover (`ItemUsageTracker`)
| event | object | value | details |
|---|---|---|---|
| `hover_enter` (קטגוריה `interaction`, חזר) | שם החפץ | | היד מתקרבת/נוגעת בחפץ. שורה אחת לחפץ גם אם יש לו כמה נקודות אחיזה |
| `hover_exit` (חזר) | שם החפץ | | היד התרחקה |

- הוחזר אחרי שהוסר ב-"No Hover in data". נכתב רק לחפצים עם `Track Hover` דלוק ב-`ItemUsageTracker` (כרגע כולם חוץ מהחלון).
- כשיש hover לפני תפיסה, שורת `select` מקבלת שוב `hover_to_select_s` (כמה זמן היד היססה לפני התפיסה).
- **`Backpack` (תוקן):** שורות `select` / `unselect` / `hover` של התיק, ו-`totalHeldSeconds` שלו ב-JSON, הן עכשיו רק על יד שמחזיקה את התיק עצמו. בריצות עד 17.12.2026 הן עקבו אחרי חפץ שנמצא ב-`Slot_2_1` ולא אחרי היד, ולכן אין להשתמש בהן בניתוח.
