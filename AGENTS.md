# Agents instructions


## Project structure

- Group related classes (or views if work in front-end) into a single folder to form modules with clear technical and business responsibilities. Avoid placing every files in the root folder.


## Coding convention

Apply these rules when writing or editing C# anywhere in this repository:

- Follow SOLID principles and best practices for object-oriented design when possible. Balance between complexity and maintainability. Avoid premature optimization.
- Put exactly one blank line between consecutive statements inside a block. Local variable declarations count as statements.
- Keep the lines of a single multiline statement together. For example, keep a method call and its argument lines together.
- Put exactly two blank lines between distinct groups of logic, such as between the last public method and the first private method.
- Place public methods at the top of the class and private methods at the bottom.
- In classes with many methods, use named `#region` and `#endregion` directives where they help group methods by their access modifier or business responsibility. For example: `#region Public Methods` and `#region Private Methods`. Preserve the public-before-private order for methods. Private variables should be declared at the top of the class, follow with public properties, then constructors, then methods.
- Centralize configurations, either by module or by business, to make it easy to find and change all available configurable options. Avoid scattering configuration values across the codebase. For example, app-wide configurations should be in `src/Campuchia/Configuration/` and module-specific configurations should be in `src/ModuleName/Configuration/`.


## Database

- Add a numbered SQL migration under `/src/Database/migrations/` for each schema change. Apply it to the previous release schema during verification.
- Update `document/database-schema.md` in the same change as any database schema change. Keep the documented tables, columns, relationships, constraints and indexes in sync with the schema definition.
- Assess expected row growth and storage impact for every new table. Where pruning is needed, document the retention rules and which records must be preserved in `document/database-schema.md`. Treat how pruning is carried out as an implementation decision.
- Monetary amount column's name should not contains currency subfix. Store the numeric amount only. If system uses single currency, assume that's the currency. If system supports multiple currency, add a `Currency` column. For example, if the column stores amount, and system uses VND, then the name should be `Amount`, not `AmountVND`.


## UI layout

- Follow the [Campuchia brand guidelines](branding/README.md) for all UI changes. Reuse the palette variables in `src/Campuchia/wwwroot/common/editor.css` and keep the served logo and icons in sync with `branding/`.

- Separate modal headers, bodies, and footers with consistent padding or margins. Consider a subtle border between these regions when it helps distinguish them.
- In general, use whitespace to separate sections within body.


## General notes

- This document is a guideline, not a strict rule. Use your judgment to balance between following the guide and achieving the best solution for the problem at hand. Suggest changes to reviewer when you find a better way to do things.
