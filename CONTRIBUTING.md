# Contributing
If you are interested in more information, documentation and news regarding recent updates, please check the [Wiki](https://github.com/perpetualKid/ORTS-MG/wiki).
The wiki also welcomes updates and submissions of new pages.

## Discussions
If you have bright ideas, questions or other topics to discuss, please share them in the [Discussions](https://github.com/perpetualKid/ORTS-MG/discussions) section.

## Issues
To report bugs or other issues, use the [Issue Tracker](https://github.com/perpetualKid/ORTS-MG/issues). Please provide as much input possible, ideally attaching log files or other relevant and supporting information.

## Areas for contribution
Anyone is welcome to contribute, and this is not limited to programmers writing code. There are many areas which would benefit from a wide range of skills, experience or purely passion, such as improvements to visual designs, documentation and translations, support with project management and feature planning, software architecture and design, or research for new technologies and frameworks. Check the contribution guidelines for further details, submit change proposals through [pull requests](https://github.com/perpetualKid/ORTS-MG/pulls), or introduce your thoughts for contribution in a [Discussion](https://github.com/perpetualKid/ORTS-MG/discussions).

## Localization for substantial UI changes

Verify that new or changed GetText messages are discoverable, refresh the maintained `.pot` templates for the affected modules, and regenerate their `qps-ploc.po` catalogs with `Source/Locales/Update-Pseudo.ps1`. Review the generated diffs for missing messages and broken placeholders. Leave human translations and unrelated catalogs unchanged.

GetText source references (`#:`) are relative to the directory containing the generated template. When updating a maintained template, extract directly to its final location rather than copying a template generated in a temporary directory. Check that the references resolve from the catalog directory; for example, `..\..\Menu\MainForm.cs` in the Menu catalog points to `Source\Menu\MainForm.cs`.

Correcting source references does not require changing human translations or rebuilding `.mo` files. If translators need current references or new message IDs, synchronize the relevant `.po` files with the refreshed template in a separate step and review any fuzzy matches rather than accepting them as translations.
