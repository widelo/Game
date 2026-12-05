// Compact table for LevelGenProfile.difficulty: one line per FloorDifficulty row instead of a nine-field foldout.
// LevelGenProfile already has a CustomEditor (LevelGenProfileEditor, DrawDefaultInspector), so this is a property
// drawer for the row type: the first row also draws the buttons and the column header. Rows stay sorted by fromFloor.
using LevelGen.Unity;
using UnityEditor;
using UnityEngine;

namespace Game.Editor
{
    [CustomPropertyDrawer(typeof(FloorDifficulty))]
    public sealed class DifficultyCurveEditor : PropertyDrawer
    {
        static readonly string[] Fields =
            { "fromFloor", "stalkers", "stalkerSpeed", "extraDarkRoomChance", "creepers", "medkits", "tripwires", "lanternOilSeconds", "oilCans" };
        static readonly GUIContent[] Headers =
        {
            new GUIContent("Floor", "First floor this row applies to (it holds until the next row's floor)."),
            new GUIContent("Stalkers", "Stalkers on the floor (1-4)."),
            new GUIContent("Speed", "Multiplier on every stalker speed (0.5-1.5). Above about 1.07 a sprint no longer escapes."),
            new GUIContent("Dark", "Added to the profile's darkRoomChance (0-1)."),
            new GUIContent("Creepers", "Creepers on the floor (0-6)."),
            new GUIContent("Medkits", "Medkits placed in rooms (0-6)."),
            new GUIContent("Tripwires", "Trip wires strung across corridors (0-8)."),
            new GUIContent("Oil s", "Lantern oil granted at floor start, seconds at full flame (30-600)."),
            new GUIContent("Oil cans", "Oil cans placed in rooms (0-6)."),
        };
        static readonly Vector2[] Limits =
            { new Vector2(1, 999), new Vector2(1, 4), new Vector2(0.5f, 1.5f), new Vector2(0, 1), new Vector2(0, 6),
              new Vector2(0, 6), new Vector2(0, 8), new Vector2(30, 600), new Vector2(0, 6) };
        const float RemoveWidth = 20f, Gap = 2f;

        static int IndexOf(SerializedProperty p)
        {
            int open = p.propertyPath.LastIndexOf('[');
            return open < 0 ? -1 : int.Parse(p.propertyPath.Substring(open + 1, p.propertyPath.Length - open - 2));
        }

        static string ArrayPath(SerializedProperty p)
        {
            int i = p.propertyPath.LastIndexOf(".Array.data[");
            return i < 0 ? null : p.propertyPath.Substring(0, i);
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float line = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
            return IndexOf(property) == 0 ? 3 * line : line;
        }

        public override void OnGUI(Rect rect, SerializedProperty property, GUIContent label)
        {
            float line = EditorGUIUtility.singleLineHeight, step = line + EditorGUIUtility.standardVerticalSpacing;
            int index = IndexOf(property);
            string arrayPath = ArrayPath(property);
            Object target = property.serializedObject.targetObject;
            var row = new Rect(rect.x, rect.y, rect.width, line);

            if (index == 0 && arrayPath != null)
            {
                float half = (row.width - Gap) / 2f;
                if (GUI.Button(new Rect(row.x, row.y, half, line), "Add row"))
                    Later(target, arrayPath, a =>
                    {
                        a.InsertArrayElementAtIndex(a.arraySize - 1);   // copies the last row
                        var added = a.GetArrayElementAtIndex(a.arraySize - 1).FindPropertyRelative("fromFloor");
                        added.intValue += 1;
                    });
                if (GUI.Button(new Rect(row.x + half + Gap, row.y, half, line), "Reset to default curve") && target is LevelGenProfile profile)
                    EditorApplication.delayCall += () =>
                    {
                        if (profile == null) return;
                        Undo.RecordObject(profile, "Reset difficulty curve");
                        profile.difficulty = FloorDifficulty.DefaultCurve();
                        EditorUtility.SetDirty(profile);
                    };
                row.y += step;
                var header = EditorStyles.miniLabel;
                for (int c = 0; c < Fields.Length; c++) EditorGUI.LabelField(Cell(row, c), Headers[c], header);
                row.y += step;
            }

            EditorGUI.BeginChangeCheck();
            for (int c = 0; c < Fields.Length; c++)
            {
                var f = property.FindPropertyRelative(Fields[c]);
                if (f == null) continue;
                Rect cell = Cell(row, c);
                if (f.propertyType == SerializedPropertyType.Integer)
                    f.intValue = Mathf.Clamp(EditorGUI.IntField(cell, f.intValue), (int)Limits[c].x, (int)Limits[c].y);
                else
                    f.floatValue = Mathf.Clamp(EditorGUI.FloatField(cell, f.floatValue), Limits[c].x, Limits[c].y);
            }
            bool changed = EditorGUI.EndChangeCheck();

            if (arrayPath != null && GUI.Button(new Rect(row.xMax - RemoveWidth, row.y, RemoveWidth, line),
                                                new GUIContent("x", "Remove this row")))
                Later(target, arrayPath, a => a.DeleteArrayElementAtIndex(index));
            else if (changed && arrayPath != null)
                Later(target, arrayPath, _ => { });   // re-sort after a fromFloor edit
        }

        static Rect Cell(Rect row, int column)
        {
            float w = (row.width - RemoveWidth - Gap * Fields.Length) / Fields.Length;
            return new Rect(row.x + column * (w + Gap), row.y, w, row.height);
        }

        /// <summary>Array edits and the sort run after the GUI pass, so the list never changes under the drawer.</summary>
        static void Later(Object target, string arrayPath, System.Action<SerializedProperty> edit)
        {
            EditorApplication.delayCall += () =>
            {
                if (target == null) return;
                var so = new SerializedObject(target);
                var a = so.FindProperty(arrayPath);
                if (a == null || !a.isArray) return;
                edit(a);
                // Insertion sort by fromFloor (a handful of rows).
                for (int i = 1; i < a.arraySize; i++)
                    for (int j = i; j > 0 && Floor(a, j) < Floor(a, j - 1); j--)
                        a.MoveArrayElement(j, j - 1);
                so.ApplyModifiedProperties();
            };
        }

        static int Floor(SerializedProperty a, int i) => a.GetArrayElementAtIndex(i).FindPropertyRelative("fromFloor").intValue;
    }
}
