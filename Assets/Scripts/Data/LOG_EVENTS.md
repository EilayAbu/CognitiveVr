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
| `toast_inserted` / `toast_removed` (עודכן) | | נוסף `power_on=0/1` |
| `toaster_cooking_started` | | `order=power_first` (הטוסטר דלק ריק לפני שהטוסט נכנס) / `toast_first` · `empty_run_s` כמה זמן דלק ריק · `since_power_on_s` · `since_toast_in_s` |
| `toaster_state` במעבר ל-Ready (עודכן) | | נוסף `cook_s` (צריך להיות ≈60 = Cook Time) · `wall_s` (ההפרש = זמן שהבישול הושהה) |

- **ב-JSON** (`toasterTask`): `cookingOrder`, `emptyRunSeconds`.
- **התנהגות:** הבישול סופר רק כשהטוסט בפנים, המכסה סגור והחשמל דלוק. 60 השניות נספרות מרגע שכל השלושה מתקיימים, ולא מרגע הדלקת הטוסטר.

## גשם / חלון (`WindowPuddleTaskBridge`)
- **שדה חדש `since_rain_alert_s`:** נוסף ל-`rain_task_start`, `rain_task_window_opened`, `rain_task_first_action`, `rain_task_window_closed`, `rain_task_puddle_cleaned`, `rain_task_complete`.
- **ב-`rain_task_start`:** הערך צריך להיות ≈30, כי זה ה-OpenDelay של החלון אחרי ההתראה.
- **ב-JSON** (`windowPuddleTask`): `rainAlertAt`, `taskStartSinceRainAlert`, `windowOpenedSinceRainAlert`, `windowClosedSinceRainAlert`.

## משימת המפתח (`KeyTaskBridge`)
| event | value | details |
|---|---|---|
| `key_first_seen` (עודכן) | t_logger | `distance_m` · `hint_delay_s` – **ספירת הרמזים מתחילה כאן** (אם הושטת יד לא התחילה אותה קודם) |
| `key_hint_countdown_started` (עודכן) | t_logger | הושטת יד התחילה את ספירת הרמזים לפני מבט: יד נכנסה ל-`KeyReachZone`, או הורמה מעל הראש מתחת לאזור. נרשם מיד בכניסה (לא ביציאה) · `source=reach` · `hand=` · `hint_delay_s` |
| `key_hint_started` (היה `key_hint_glow_on`) | t_logger | `hint=glow` · `since_first_seen_s` |
| `key_hint_chair_nudge` (עודכן) | מספר נדנוד | `nudge` · `dist_to_snap_m` מרחק הסולם מנקודת ההצמדה · `planned_inch_m` כמה הוא אמור לזוז · `since_hint_start_s` |
| `key_hint_chair_inched` (חדש) | מטרים שזז | אחרי הנדנוד הסולם זוחל לאט לכיוון אזור ההצמדה (`ChairSnapZone`), חצי מהמרחק, ב-8 צעדים קטנים · `moved_m` · `left_m` כמה נשאר · `stopped=done/held/blocked/cancelled` (נתפס / נתקע במכשול / הרמזים נעצרו) · `nudge` · `since_hint_start_s` |
| `key_hint_chair_nudge_skipped` | נדנודים עד כה | נדנוד מתוזמן שלא קרה (הכיסא מוחזק או זז) · `skipped` · `since_hint_start_s` |
| `key_reach_attempt` (עודכן) | מספר ניסיון | `obj=` מה נכנס לאזור (יד או כל אובייקט פיזיקלי: מטריה, מגב, כיסא…; היה `hand=`). יד שמורמת מעל הראש מתחת לאזור (עד 25 ס"מ מהצדדים) נספרת גם · `attempt` · `in_stool_zone`. **עמודת `initiative_measurment` = `true`** בשורה הזו (רק בה, לא בשאר שורות המפתח). ניסיונות לפני לחיצת Start לא נרשמים בכלל |
| `key_task_solved` (נוקה) | t_logger | ראו למטה |

שדות `key_task_solved`:
- **`method`:** איך נפתרה המשימה: `hand` (דרך השרפרף) / `umbrella` / `mop`.
- **`solve_s`:** זמן הפתרון מתחילת הסשן (t_session).
- **`since_first_seen_s`:** כמה זמן עבר מהמבט הראשון על המפתח ועד הפתרון.
- **`first_attempt`:** מה ניסה קודם: `stool` / `reach` / `umbrella` / `mop`.
- **`reach_attempts`:** כמה פעמים משהו נכנס לאזור סביב המפתח.
- **`stool_visits`:** כמה ביקורים היו בנקודת השרפרף כשהשרפרף שם (ראו "ביקור בשרפרף").
- **`slow_hits`:** מכות בכלי שהיו איטיות מדי להפיל את המפתח.
- **הוסר:** `tool` (מעולם לא התמלא).

**הוסרו השורות לכל ביקור באזור השרפרף:** `key_stool_zone_enter`, `key_stool_zone_exit`, `key_stool_standable`. נשארת רק הספירה: `stool_visits` למעלה, וב-JSON `stoolZoneEnterCount`, `totalStoolZoneSeconds`, `stoolStandableCount`. ביקורים לפני לחיצת Start (בזמן ההוראות) לא נספרים, ולכן גם לא נרשמים כ-`first_attempt=stool`.

### ביקור בשרפרף (הגדרה מעודכנת)
ביקור נספר רק כשכל אלה מתקיימים:
- **הראש** בתוך קופסת האזור (`chair&keymission/zone`) או עד 10 ס"מ ממנה, במישור האופקי. קפסולת השחקן לא נוספת.
- **השרפרף עצמו** נמצא שם, באותו מרחק.
- אחרי Start ולפני שהמפתח נפתר.

הביקור נגמר כשהראש או השרפרף מתרחקים יותר מ-20 ס"מ. השוליים ניתנים לשינוי ב-`KeyTaskBridge` (`Visit Enter Margin` / `Visit Exit Margin`).

משפיע על: `stool_visits`, `stoolZoneEnterCount`, `totalStoolZoneSeconds`, `stoolStandableCount`, `triedStool`, `first_attempt=stool`, `in_stool_zone`, `after_stool_zone`. עמידה מתחת למדף בלי שרפרף לא נספרת (הושטת יד עדיין נרשמת ב-`key_reach_attempt`).

**נתונים מריצות קודמות לא ניתנים להשוואה:** אז נספרה כל כניסה של קפסולת השחקן לאזור, גם בלי שרפרף, גם ליד הטוסטר וגם אחרי הפתרון.

אזור המבט במפתח הורחב ל-20° כניסה / 26° יציאה (`chair&keymission.prefab`, `DelayedGazeGlow`).

- **זהירות רמז:** הסולם והמגב מקבלים עכשיו אותה זהירות כמו המטריה (GazeGlow + Outline על האובייקט עצמו). הזהירות נראית רק כשמסתכלים לכיוון האובייקט (עד 20°).
- **זחילת הסולם:** הגדרות ב-`ChairNudge` (על Ladder): `Inch Fraction` (0.5), `Inch Steps` (8), `Inch Step Seconds` (0.4), `Inch Pause Seconds` (0.3). כל צעד נבדק מול מכשולים, והרצפה וטריגרים לא נחשבים. כל נדנוד נוסף מזיז חצי מהמרחק שנשאר.
- **ב-JSON** (`keyTask`): `chairInchedMeters`, `chairDistanceToSnapAfterInch`.

## יציאה (`SessionEndTrigger`)
אפשר לצאת בכל זמן, עם תיק או בלי. ההחלטה לפי מיקום **הראש** ביחס לקופסת הדלת (EndSessionTrigger), והגובה לא נבדק.

| event | value | details |
|---|---|---|
| `exit_pre_zone_enter` | מספר ביקור | נכנס לאזור הדלת (לפני היציאה האמיתית) · `visit` · `backpack_taken` · `backpack_dist_m` · `items` |
| `exit_pre_zone_return` | שניות באזור | חזר פנימה לבית ("נזכר במשהו") · `visit` · `time_in_zone_s` · `returns` |
| `exit_complete` | פריטים בתיק | `backpack_taken=0/1` (התיק עד 1.5 מ' מהראש) · `backpack_dist_m` · `items` · `item_list` · `pre_zone_visits` · `pre_zone_returns` · `time_in_pre_zone_s` |
| `exit_timeout` | פריטים בתיק | הזמן נגמר (540 שנ'). אותם שדות + `in_pre_zone` |
| `planned_end_reached` (קטגוריה `session`) | שניות מ-Start | סימון בלבד: עברו 420 שנ' (הסיום המתוכנן). הסשן והלוג ממשיכים עד 540 · `planned_end_s` · `auto_end_at_s`. לא נכתבת אם המשתתף כבר יצא |

- **הוסר:** `exit_denied`. אין יותר תנאי של 5 פריטים.
- **ב-JSON:** בלוק `exit` חדש, עם `how`, `backpackTaken`, `backpackDistanceMeters`, `itemsInBackpack`, `preZoneVisits`, `preZoneReturns`, `atSessionSeconds`.
- **`endReason`:** `exit_player` (היה `exit_with_backpack`) / `simulation_timeout` / `manual`.
- **משך הלוג:** `SessionDuration` ב-MainScene שונה מ-420 ל-545. הלוג נשאר פתוח עד הסיום ב-540, ו-545 הוא רק גיבוי.

## נגיעה – hover (`ItemUsageTracker`)
| event | object | value | details |
|---|---|---|---|
| `hover_enter` (קטגוריה `interaction`, חזר) | שם החפץ | | היד מתקרבת/נוגעת בחפץ. שורה אחת לחפץ גם אם יש לו כמה נקודות אחיזה |
| `hover_exit` (חזר) | שם החפץ | | היד התרחקה |

- הוחזר אחרי שהוסר ב-"No Hover in data". נכתב רק לחפצים עם `Track Hover` דלוק ב-`ItemUsageTracker` (כרגע כולם חוץ מהחלון).
- כשיש hover לפני תפיסה, שורת `select` מקבלת שוב `hover_to_select_s` (כמה זמן היד היססה לפני התפיסה).
