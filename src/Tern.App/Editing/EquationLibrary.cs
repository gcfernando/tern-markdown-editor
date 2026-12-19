using System.Globalization;
using System.Text.RegularExpressions;

namespace Tern.App.Editing;

public sealed record EquationTemplate(string Topic, string Name, string Latex, string Description, string Parameters)
{
    public IReadOnlyList<(string Symbol, string Label)> Fields { get; } = Parameters.Split(',')
        .Select(p => p.Split(':')).Select(p => (p[0], p[1])).ToArray();

    // Validate explicit values only. A symbol or expression can stand for an unknown quantity.
    public string? FieldProblem(int index, IReadOnlyList<string> entries)
    {
        var (symbol, label) = Fields[index];
        var text = entries[index].Trim();
        if (text.Contains('=')) return "Enter the value only, without an equals sign.";
        static bool Number(string input, out decimal value) => decimal.TryParse(
            input.Trim().Replace('−', '-'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value);
        if (!Number(text, out var value)) return null;
        if (Name == "Slope" && symbol == "x_{2}" && Number(entries[0], out var first) && first == value)
            return "The two x values must differ for a finite slope.";
        if (Name == "Quadratic formula" && symbol == "a" && value == 0)
            return "The coefficient of x² cannot be zero in a quadratic equation.";
        if (Name == "Finite geometric series" && symbol == "r" && value == 1)
            return "This formula divides by 1 − r. Choose a ratio other than 1.";
        if (Name == "Integral power rule" && symbol == "n" && value == -1)
            return "This rule divides by n + 1. Choose a power other than −1.";
        if (Name == "Change of logarithm base" && (value <= 0 || symbol == "b" && value == 1))
            return "Use a positive value and a positive base other than 1.";
        if (label is "Number of values" or "Population size" or "Number of predictions" or "Periods per year"
            or "Number of terms" or "Position" or "Number of outcomes" or "Sample size" or "Number of sides"
            or "Total items" or "Items chosen" or "True positives" or "False positives" or "False negatives")
        {
            var minimum = label switch
            {
                "Sample size" => 2, "Number of sides" => 3,
                "Total items" or "Items chosen" or "True positives" or "False positives" or "False negatives" => 0,
                _ => 1
            };
            if (value < minimum || value % 1 != 0) return $"Enter a whole number of at least {minimum}.";
            if (label == "Items chosen" && Number(entries[0], out var total) && value > total)
                return "Items chosen cannot exceed the total.";
        }
        if (label is "Radius" or "Height" or "Width" or "Length" or "Side length" or "Standard deviation"
            or "First short side" or "Second short side" or "Longest side" or "Volume" or "Area" or "Frequency"
            && value <= 0) return "Enter a value greater than zero.";
        if (label is "Total" or "Original value" or "Initial cost" && value == 0)
            return "This formula divides by this value. Enter a nonzero number.";
        if (Name == "Speed" && symbol == "t" && value <= 0) return "Elapsed time must be greater than zero.";
        return null;
    }

    // Match original tokens once. Substituted values must never become inputs to subsequent replacements.
    private static readonly Regex Tokens = new(
        @"\\(?:begin|end)\{[a-z]+\}|a_\{n\}|(?:\\[a-zA-Z]+|TP|FP|FN|[a-zA-Z])(?:_\{[0-9]+\})?",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    public string Fill(IReadOnlyDictionary<string, string> values) => Tokens.Replace(Latex, match =>
    {
        if (!values.TryGetValue(match.Value, out var value))
            return match.Value == "a_{n}" && values.TryGetValue("n", out var index) ? "a_{" + index + "}" : match.Value;
        if (value == match.Value) return match.Value;
        if (value.Length == 1 && char.IsLetter(value[0])) return value;
        // Keep adjacent factors distinct and preserve the base of a power, including negative values.
        return @"\left(" + value + @"\right)";
    });

    public override string ToString() => Name;
}

public static class EquationLibrary
{
    public static IReadOnlyList<EquationTemplate> All { get; } = Array.AsReadOnly<EquationTemplate>([
        new("Geometry", "Area of a circle", @"A=\pi {r}^{2}", "A is the area. Enter the radius in place of r.", @"r:Radius"),
        new("Geometry", "Circumference of a circle", @"C=2\pi {r}", "C is the distance around a circle of radius r.", @"r:Radius"),
        new("Geometry", "Area of a triangle", @"A=\frac{{b}{h}}{2}", "Multiply base b by perpendicular height h and halve the result.", @"b:Base,h:Height"),
        new("Geometry", "Area of a rectangle", @"A={w}\times {h}", "Multiply width w by height h.", @"w:Width,h:Height"),
        new("Geometry", "Pythagorean theorem", @"{a}^{2}+{b}^{2}={c}^{2}", "For a right triangle, c is the longest side and a and b are the other sides.", @"a:First short side,b:Second short side,c:Longest side"),
        new("Geometry", "Volume of a sphere", @"V=\frac{4}{3}\pi {r}^{3}", "V is the volume of a sphere with radius r.", @"r:Radius"),
        new("Geometry", "Volume of a cylinder", @"V=\pi {r}^{2}{h}", "Use radius r and height h.", @"r:Radius,h:Height"),
        new("Geometry", "Distance between points", @"d=\sqrt{(x_{2}-x_{1})^{2}+(y_{2}-y_{1})^{2}}", "Find the straight-line distance between two points in a plane.", @"x_{1}:First x,y_{1}:First y,x_{2}:Second x,y_{2}:Second y"),
        new("Algebra", "Percentage", @"P=\frac{x}{y}\times 100", "Express part x as a percentage of total y.", @"x:Part,y:Total"),
        new("Algebra", "Quadratic formula", @"x=\frac{-b\pm\sqrt{b^{2}-4ac}}{2a}", "Find the roots of ax² + bx + c = 0, where a is nonzero.", @"a:Coefficient of x²,b:Coefficient of x,c:Constant"),
        new("Algebra", "Slope", @"m=\frac{y_{2}-y_{1}}{x_{2}-x_{1}}", "Change in y divided by change in x for a nonvertical line.", @"x_{1}:First x,y_{1}:First y,x_{2}:Second x,y_{2}:Second y"),
        new("Algebra", "Straight line", @"y={m}x+{b}", "m is the slope and b is the vertical intercept.", @"m:Slope,b:Vertical intercept,x:Input"),
        new("Algebra", "Difference of squares", @"a^{2}-b^{2}=(a+b)(a-b)", "Factor the difference of two squares.", @"a:First term,b:Second term"),
        new("Algebra", "Square of a sum", @"(a+b)^{2}=a^{2}+2ab+b^{2}", "Expand a squared pair of terms.", @"a:First term,b:Second term"),
        new("Algebra", "Matrix", @"A=\begin{pmatrix}{a}&{b}\\{c}&{d}\end{pmatrix}", "Select each entry to edit a two-by-two matrix.", @"a:Top left,b:Top right,c:Bottom left,d:Bottom right"),
        new("Algebra", "Determinant", @"\begin{vmatrix}{a}&{b}\\{c}&{d}\end{vmatrix}=ad-bc", "Subtract the product of the off-diagonal entries from the product of the main diagonal.", @"a:Top left,b:Top right,c:Bottom left,d:Bottom right"),
        new("Trigonometry", "Sine and cosine", @"\sin^{2}(x)+\cos^{2}(x)=1", "The squared sine and cosine of the same angle add to one.", @"x:Angle"),
        new("Trigonometry", "Tangent", @"\tan(x)=\frac{\sin(x)}{\cos(x)}", "Divide sine by cosine where cosine is nonzero.", @"x:Angle"),
        new("Trigonometry", "Cosine rule", @"c^{2}=a^{2}+b^{2}-2ab\cos(C)", "C is the angle between sides a and b, opposite side c.", @"a:First side,b:Second side,C:Included angle"),
        new("Statistics", "Average (mean)", @"\bar{x}=\frac{1}{n}\sum_{i=1}^{n}x_{i}", "Add all observations and divide by their count n.", @"n:Number of values"),
        new("Statistics", "Population variance", @"\sigma^{2}=\frac{1}{N}\sum_{i=1}^{N}(x_{i}-\mu)^{2}", "Average the squared differences from the population mean μ.", @"N:Population size,\mu:Mean"),
        new("Statistics", "Standard deviation", @"\sigma=\sqrt{\frac{1}{N}\sum_{i=1}^{N}(x_{i}-\mu)^{2}}", "Take the square root of the population variance.", @"N:Population size,\mu:Mean"),
        new("Statistics", "Z-score", @"z=\frac{x-\mu}{\sigma}", "Express the distance from the mean μ in standard deviations σ.", @"x:Value,\mu:Mean,\sigma:Standard deviation"),
        new("Statistics", "Weighted average", @"\bar{x}=\frac{\sum_{i=1}^{n}w_{i}x_{i}}{\sum_{i=1}^{n}w_{i}}", "Weight each value x by its weight w, then divide by the total weight.", @"n:Number of values"),
        new("Calculus", "Power rule", @"\frac{d}{dx}x^{n}=nx^{n-1}", "Differentiate a power of x.", @"n:Power"),
        new("Calculus", "Definite integral", @"I=\int_{0}^{1}{\frac{x^{2}}{\sqrt{1+x^{2}}}}\,d{x}", "Edit the limits, expression and variable of integration.", @"x:Variable"),
        new("Calculus", "Fundamental theorem", @"\int_{a}^{b}f(x)\,dx=F(b)-F(a)", "F is an antiderivative of continuous f on the interval.", @"a:Lower limit,b:Upper limit"),
        new("Calculus", "Product rule", @"(uv)'=u'v+uv'", "Differentiate two functions multiplied together.", @"u:First function,v:Second function"),
        new("Physics", "Speed", @"v=\frac{d}{t}", "Average speed equals distance d divided by elapsed time t.", @"d:Distance,t:Time"),
        new("Physics", "Mass–energy equivalence", @"E={m}c^{2}", "Rest energy E for mass m, with c the speed of light.", @"m:Mass,c:Speed of light"),
        new("Physics", "Newton’s second law", @"F={m}{a}", "For constant mass m, the net force is mass times acceleration a.", @"m:Mass,a:Acceleration"),
        new("Physics", "Kinetic energy", @"E_{k}=\frac{1}{2}{m}{v}^{2}", "Classical kinetic energy for mass m moving at speed v.", @"m:Mass,v:Speed"),
        new("Physics", "Ohm’s law", @"V={I}{R}", "Voltage V equals current I times resistance R.", @"I:Current,R:Resistance"),
        new("Physics", "Electrical power", @"P={V}{I}", "Multiply voltage V by current I for a DC circuit.", @"V:Voltage,I:Current"),
        new("Finance", "Simple interest", @"I={P}{r}{t}", "P is principal, r is the rate per period and t is the number of periods.", @"P:Starting amount,r:Rate as a decimal,t:Years"),
        new("Finance", "Compound interest", @"A=P(1+\frac{r}{n})^{nt}", "P is principal, r the annual rate, n periods per year and t years.", @"P:Starting amount,r:Annual rate as a decimal,n:Periods per year,t:Years"),
        new("Finance", "Return on investment", @"ROI=\frac{G-C}{C}\times100", "G is the final value and C the initial cost. The result is a percentage.", @"G:Final value,C:Initial cost"),
        new("Data science", "Mean squared error", @"MSE=\frac{1}{n}\sum_{i=1}^{n}(y_{i}-\hat{y}_{i})^{2}", "Average the squared differences between actual and predicted values.", @"n:Number of predictions"),
        new("Data science", "Linear regression", @"\hat{y}=\beta_{0}+\beta_{1}x", "Predict y from x using an intercept and slope.", @"\beta_{0}:Intercept,\beta_{1}:Slope,x:Input"),
        new("Data science", "Sigmoid function", @"\sigma(x)=\frac{1}{1+e^{-x}}", "Map a real input to a value between zero and one.", @"x:Input"),
        new("Data science", "Gradient descent", @"\theta_{t+1}=\theta_{t}-\alpha\nabla J(\theta_{t})", "Update parameters θ using step size α and the gradient of objective J.", @"\alpha:Learning rate,t:Step"),
        new("Geometry", "Perimeter of a rectangle", @"P=2({w}+{h})", "Double the sum of width w and height h.", @"w:Width,h:Height"),
        new("Geometry", "Area of a square", @"A={s}^{2}", "Square the side length s.", @"s:Side length"),
        new("Geometry", "Area of a trapezoid", @"A=\frac{({a}+{b}){h}}{2}", "Average the two parallel sides and multiply by the perpendicular height.", @"a:First base,b:Second base,h:Height"),
        new("Geometry", "Area of a parallelogram", @"A={b}\times {h}", "Multiply base b by perpendicular height h.", @"b:Base,h:Height"),
        new("Geometry", "Area of an ellipse", @"A=\pi {a}{b}", "Use the two semiaxis lengths a and b.", @"a:First semi-axis,b:Second semi-axis"),
        new("Geometry", "Surface area of a sphere", @"A=4\pi {r}^{2}", "Use the sphere radius r.", @"r:Radius"),
        new("Geometry", "Volume of a cone", @"V=\frac{\pi {r}^{2}{h}}{3}", "Use base radius r and perpendicular height h.", @"r:Radius,h:Height"),
        new("Geometry", "Volume of a cube", @"V={s}^{3}", "Cube the side length s.", @"s:Side length"),
        new("Geometry", "Volume of a rectangular box", @"V={l}\times {w}\times {h}", "Multiply length, width and height.", @"l:Length,w:Width,h:Height"),
        new("Geometry", "Arc length", @"s={r}\theta", "Multiply radius r by the central angle in radians.", @"r:Radius,\theta:Angle in radians"),
        new("Geometry", "Circular sector area", @"A=\frac{{r}^{2}\theta}{2}", "The central angle θ is in radians.", @"r:Radius,\theta:Angle in radians"),
        new("Geometry", "Circle equation", @"(x-{h})^{2}+(y-{k})^{2}={r}^{2}", "The circle has center (h, k) and radius r.", @"h:Center x,k:Center y,r:Radius"),
        new("Geometry", "Interior angle sum", @"S=({n}-2)\times180\degree", "Sum the interior angles of a simple polygon with n sides.", @"n:Number of sides"),
        new("Algebra", "Percentage change", @"\frac{b-a}{a}\times100", "Compare new value b with nonzero starting value a.", @"a:Original value,b:New value"),
        new("Algebra", "Discriminant", @"\Delta={b}^{2}-4{a}{c}", "For a quadratic, the sign determines the number of distinct real roots.", @"a:Coefficient of x²,b:Coefficient of x,c:Constant"),
        new("Algebra", "Square of a difference", @"(a-b)^{2}=a^{2}-2ab+b^{2}", "Expand a squared difference.", @"a:First term,b:Second term"),
        new("Algebra", "Sum of cubes", @"a^{3}+b^{3}=(a+b)(a^{2}-ab+b^{2})", "Factor two cubes added together.", @"a:First term,b:Second term"),
        new("Algebra", "Difference of cubes", @"a^{3}-b^{3}=(a-b)(a^{2}+ab+b^{2})", "Factor two cubes subtracted from each other.", @"a:First term,b:Second term"),
        new("Algebra", "Arithmetic sequence", @"a_{n}=a_{1}+(n-1)d", "d is the fixed difference between terms.", @"a_{1}:First term,n:Position,d:Common difference"),
        new("Algebra", "Arithmetic series", @"S_{n}=\frac{n(a_{1}+a_{n})}{2}", "Multiply the average of the first and last terms by the number of terms.", @"a_{1}:First term,a_{n}:Last term,n:Number of terms"),
        new("Algebra", "Geometric sequence", @"a_{n}=a_{1}r^{n-1}", "r is the common ratio between consecutive terms.", @"a_{1}:First term,n:Position,r:Common ratio"),
        new("Algebra", "Finite geometric series", @"S_{n}=a_{1}\frac{1-r^{n}}{1-r}", "Sum n terms when the common ratio r differs from one.", @"a_{1}:First term,n:Number of terms,r:Common ratio"),
        new("Algebra", "Change of logarithm base", @"\log_{b}x=\frac{\ln x}{\ln b}", "Use positive x and positive base b different from one.", @"b:Base,x:Value"),
        new("Algebra", "Product of powers", @"x^{a}x^{b}=x^{a+b}", "Add exponents for powers of the same positive base.", @"x:Base,a:First power,b:Second power"),
        new("Algebra", "Point-slope equation", @"y-y_{1}=m(x-x_{1})", "Use a point on a line and its slope m.", @"m:Slope,x_{1}:Known x,y_{1}:Known y"),
        new("Trigonometry", "Degrees to radians", @"\theta=\frac{d\pi}{180}", "Convert an angle d in degrees to radians.", @"d:Angle in degrees"),
        new("Trigonometry", "Sine rule", @"\frac{a}{\sin A}=\frac{b}{\sin B}=\frac{c}{\sin C}", "Pair each side with its opposite angle in a triangle.", @"a:Side a,A:Angle A,b:Side b,B:Angle B,c:Side c,C:Angle C"),
        new("Trigonometry", "Double angle sine", @"\sin(2x)=2\sin(x)\cos(x)", "Write the sine of twice an angle in terms of the original angle.", @"x:Angle"),
        new("Trigonometry", "Double angle cosine", @"\cos(2x)=\cos^{2}(x)-\sin^{2}(x)", "Subtract squared sine from squared cosine.", @"x:Angle"),
        new("Trigonometry", "Sine of a sum", @"\sin(a+b)=\sin(a)\cos(b)+\cos(a)\sin(b)", "Expand the sine of two angles added together.", @"a:First angle,b:Second angle"),
        new("Trigonometry", "Cosine of a sum", @"\cos(a+b)=\cos(a)\cos(b)-\sin(a)\sin(b)", "Expand the cosine of two angles added together.", @"a:First angle,b:Second angle"),
        new("Statistics", "Sample variance", @"s^{2}=\frac{\sum_{i=1}^{n}(x_{i}-\bar{x})^{2}}{n-1}", "Use a sample with at least two observations.", @"n:Sample size"),
        new("Statistics", "Combinations", @"\binom{n}{k}=\frac{n!}{k!(n-k)!}", "Count ways to choose k items from n without regard to order.", @"n:Total items,k:Items chosen"),
        new("Statistics", "Permutations", @"P(n,k)=\frac{n!}{(n-k)!}", "Count ordered selections of k distinct items from n.", @"n:Total items,k:Items chosen"),
        new("Statistics", "Conditional probability", @"P(A\mid B)=\frac{P(A\cap B)}{P(B)}", "Find the probability of A given an event B of positive probability.", @"A:First event,B:Second event"),
        new("Statistics", "Bayes’ theorem", @"P(A\mid B)=\frac{P(B\mid A)P(A)}{P(B)}", "Update the probability of A after observing B, when the conditionals are defined.", @"A:First event,B:Second event"),
        new("Statistics", "Probability of a union", @"P(A\cup B)=P(A)+P(B)-P(A\cap B)", "Subtract the overlap to avoid counting it twice.", @"A:First event,B:Second event"),
        new("Statistics", "Expected value", @"E(X)=\sum_{i=1}^{n}x_{i}p_{i}", "Multiply each possible value by its probability and add.", @"n:Number of outcomes"),
        new("Calculus", "Chain rule", @"\frac{d}{dx}f(g(x))=f'(g(x))g'(x)", "Multiply the outer derivative by the inner derivative.", @"f:Outer function,g:Inner function"),
        new("Calculus", "Quotient rule", @"\left(\frac{u}{v}\right)'=\frac{u'v-uv'}{v^{2}}", "Differentiate a ratio where v is nonzero.", @"u:Top function,v:Bottom function"),
        new("Calculus", "Derivative of sine", @"\frac{d}{dx}\sin(x)=\cos(x)", "The angle x is in radians.", @"x:Variable"),
        new("Calculus", "Derivative of cosine", @"\frac{d}{dx}\cos(x)=-\sin(x)", "The angle x is in radians.", @"x:Variable"),
        new("Calculus", "Derivative of the exponential", @"\frac{d}{dx}e^{x}=e^{x}", "The natural exponential equals its own derivative.", @"x:Variable"),
        new("Calculus", "Derivative of natural logarithm", @"\frac{d}{dx}\ln(x)=\frac{1}{x}", "Use positive real x.", @"x:Variable"),
        new("Calculus", "Integration by parts", @"\int u\,dv=uv-\int v\,du", "Rewrite an integral using the product rule.", @"u:First function,v:Second function"),
        new("Calculus", "Integral power rule", @"\int x^{n}\,dx=\frac{x^{n+1}}{n+1}+C", "For n different from −1, add one to the power and divide by it.", @"n:Power,C:Integration constant"),
        new("Physics", "Momentum", @"p={m}{v}", "Classical momentum is mass m times velocity v.", @"m:Mass,v:Speed"),
        new("Physics", "Potential energy", @"U={m}{g}{h}", "Use a uniform gravitational field g and height h above the reference level.", @"m:Mass,g:Gravity,h:Height"),
        new("Physics", "Density", @"\rho=\frac{m}{V}", "Divide mass m by volume V.", @"m:Mass,V:Volume"),
        new("Physics", "Pressure", @"P=\frac{F}{A}", "Average pressure equals normal force divided by area.", @"F:Force,A:Area"),
        new("Physics", "Wave speed", @"v={f}\lambda", "Multiply frequency f by wavelength λ.", @"f:Frequency,\lambda:Wavelength"),
        new("Physics", "Period and frequency", @"T=\frac{1}{f}", "One cycle takes time T at frequency f.", @"f:Frequency"),
        new("Physics", "Uniform acceleration", @"v=v_{0}+{a}{t}", "Add acceleration a times time t to the initial velocity.", @"v_{0}:Initial speed,a:Acceleration,t:Time"),
        new("Physics", "Ideal gas law", @"PV=nRT", "P is pressure, V volume, n amount of gas, R the gas constant and T absolute temperature.", @"P:Pressure,V:Volume,n:Amount in moles,R:Gas constant,T:Temperature"),
        new("Physics", "Spring force", @"F=-{k}{x}", "A linear spring opposes displacement x with spring constant k.", @"k:Spring constant,x:Displacement"),
        new("Physics", "Universal gravitation", @"F=G\frac{m_{1}m_{2}}{r^{2}}", "Magnitude of gravitational force between point masses separated by r.", @"m_{1}:First mass,m_{2}:Second mass,r:Distance"),
        new("Data science", "Root mean squared error", @"RMSE=\sqrt{\frac{1}{n}\sum_{i=1}^{n}(y_{i}-\hat{y}_{i})^{2}}", "Take the square root of the mean squared prediction error.", @"n:Number of predictions"),
        new("Data science", "Precision", @"P=\frac{TP}{TP+FP}", "Fraction of predicted positives that are true positives, when any are predicted.", @"TP:True positives,FP:False positives"),
        new("Data science", "Recall", @"R=\frac{TP}{TP+FN}", "Fraction of actual positives that are detected, when any exist.", @"TP:True positives,FN:False negatives")
    ]);
}
