// The root layout loads this module in the Chinese build only. A stylesheet
// is imported with `import`, and an `import` cannot stand in a condition, so
// the layout requires this module and the module imports the stylesheet.
import "./typography-zh-cn.css";
