# OpenRevelare 2.0 · How it works

A colourist, a display and a sheet of photographic paper all need different values for the same point on a negative. Following that point from the light transmitted through the film to the final image shows how DiV3 v7 derives its six signals. For operating instructions, see User guide.

## 1. Light, density and colour spaces

### 1.1 Two stages

Stage 1 prepares the film for all three workflows. Decoding and capture correction produce linear samples. The app then corrects for the lens and flat field, handles dust and perforations, and applies any required primary transform and lamp separation. It inverts the negative using measured endpoints before applying geometry. From that same prepared film, Stage 2 can reconstruct scene light, render a cinema print or simulate photographic paper. Finished exports, scientific handoffs and the display draw on the signal at different stages.

### 1.2 Why basis changes matter

Each channel integrates the product of the illuminant spectrum $I$, film transmittance $\tau$ and detector response $s_c$ over wavelength. Ideally, dividing by the reading with the film removed gives the channel transmittance

$$T_c=\frac{\int I(\lambda)\tau(\lambda)s_c(\lambda)\,d\lambda}{\int I(\lambda)s_c(\lambda)\,d\lambda}$$

Optical density $d_c=-\log_{10}T_c$ changes the scale of each channel without mixing channels. When each layer has positive transmittance, successive layers multiply the transmittances, so their densities add. Channel mixing by a matrix $M$ generally gives different results depending on whether it comes before or after the logarithm.

$$-\log_{10}(MT)\ne M(-\log_{10}T)$$

This is why the app corrects sensor crosstalk in linear light. Residual dye errors can be fitted later in the chroma plane of endpoint-aligned densities. Even when the two matrices have the same dimensions, they are not interchangeable.

### 1.3 Working and output spaces

The linear working space is ACEScg, with AP1 primaries and a D60 white point. Inputs with a complete colour characterisation are converted into this space. Where an explicit input convention permits it, uncharacterised channels can serve as their own reference for density calculations. Interpreting those values as AP1 later is an approximation. The output space defines its own primaries, white point, transfer curve and ICC profile. The monitor ICC profile applies only to the final display.

## 2. Input front ends

### 2.1 Path B and white-light RAW

As broad-spectrum light passes through the three dye layers, each photosite integrates light across several absorption bands. The default native decoder calls LibRaw 0.22.3 through the bundled C++ bridge. For negatives, it keeps the camera’s native linear values by setting all UniWB gains to unity and omitting as-shot white balance, the camera colour matrix and display gamma. AHD demosaicing converts conventional Bayer data to floating-point RGB.

The decoder can process independent strips or tiles in parallel. Comparing the file’s black and white levels with the decoded levels and checking for saturation helps distinguish panel clipping from a black-level error. When the dark frame $B$, open-gate frame $O$ and sample $S$ match in size and capture conditions, the camera correction at each valid mosaic site is

$$T=\frac{S-B}{O-B}$$

Division cannot recover the signal if the denominator is non-positive or if the sample or reference has clipped. LCC corrects spatial variation in the optical path. Applying the flat a second time cannot restore clipped detail.

### 2.2 Path A and narrow-band RGB separation

For Path A, all three lamps illuminate the film together. Each open-gate reference records just one lamp. The strongest channel identifies the lamp colour, and the window from 40% to 60% along each image axis gives the mean vectors $v_R,v_G,v_B$. With LCC enabled, the app corrects the reference means using the centre mean of the flat and corrects the film image pixel by pixel with that same flat. Measuring amplification after both corrections keeps corner casts out of the roll-wide estimate.

Each column of the observation matrix $A$ gives the response of every sensor channel to one lamp at unit intensity. Dividing each row of the inverse by its row sum gives a matrix $M$ that preserves inputs with equal channel values.

$$A=[v_R\mid v_G\mid v_B],\quad U=A^{-1}$$
$$M_{ij}=\frac{U_{ij}}{\sum_k U_{ik}},\quad \sum_j M_{ij}=1$$

Similar lamp spectra can make the matrix ill-conditioned, amplifying noise during inversion. For a linear input column vector $x$, let $y=Mx$. Negative coefficients in the inverse can drive a channel below zero. To limit that risk, the blend uses $\varepsilon=10^{-6}$ and only channels for which $x_c-y_c>10^{-10}$ constrain the mixing fraction.

$$a_c=\frac{x_c-\varepsilon}{x_c-y_c}$$
$$\alpha=\max(0,\min(1,\min_c a_c))$$
$$T=(1-\alpha)x+\alpha y$$

All other channels take $a_c=1$. Where separation is already safe, $\alpha=1$ gives the full correction, so only pixels at risk blend back towards the input. A density-domain alternative uses the projection in section 5 to preserve the mean and transform chroma alone. Once the logarithm has been taken, however, mixing channels cannot exactly undo the original addition of sensor signals.

### 2.3 TIFF, scanner DNG and 8-bit rasters

Treating the encoded value $u=T^{1/\gamma}$ as linear transmittance gives a density of $d/\gamma$. Curves that depart from a power law, differences between channels and shadow quantisation can also affect the colour cast. A small error in transmittance changes density by approximately

$$\Delta d\approx-\frac{\Delta T}{T\ln 10}$$

A valid embedded ICC profile takes priority. OpenRevelare uses the bundled LittleCMS 2.19.1 to apply the full profile and convert the input to linear ACEScg in one pass. This covers both matrix/TRC and A2B/CLUT profiles, including PCS adaptation. The app records the profile identity and decoding decision. If it rejects an ICC profile, check the reason and choose a fallback explicitly. A device input ICC profile applies only to matching device channels that have yet to undergo colour conversion.

Without a usable embedded colour declaration, `TiffInputDetector` checks four sources of information in order.

1. If `SampleFormat` specifies IEEE floating point, the detector assumes linear data.
2. The TIFF 6.0 white point and primary chromaticities, together with a usable `TransferFunction`, describe the input space.
3. Exif `ColorSpace` can identify sRGB or Adobe RGB.
4. For scanner output, a Flextight gamma declaration in the file takes precedence over an inference based on a known application in the `Software` tag.

If the evidence is inconclusive, the app shows that it has assumed sRGB and offers a linear override. The sRGB route applies the full colour transform. The linear fallback accepts the values as supplied and leaves the primaries unknown. A manufacturer’s gamma value alone cannot identify them either. The input policy is stored in the project and forms part of the cache key.

For scanner DNGs the decoder first validates the RGB, LinearRaw or supported RGBI structure. A recognised VueScan IR channel or a separate greyscale IR page in a TIFF can reveal defects through local absorption once broad shading has been removed. IR stays separate from the colour channels. An 8-bit JPEG, BMP or PNG contains a limited set of discrete levels, so converting to floating point cannot restore lost gradation.

### 2.4 What the three input routes must provide

All three routes must deliver linear light with a clear basis for interpreting the input. Calibration references and film images must undergo the same processing. Slides retain positive polarity. Sampling the light source replaces camera white balance, while viewing exposure and black mapping are handled separately. The endpoint direction and three workflows that follow apply only to negatives.

## 3. Input primaries and system calibration

### 3.1 Why diagonal gain cancels

A fixed channel gain $k_c>0$ multiplies the sample transmittance and both reference transmittances by the same factor. All three densities therefore shift by $-\log_{10}k_c$. Let $l_c,h_c$ denote the absolute endpoints and $z_c$ the sample’s normalised position.

$$z_c=\frac{d_c-l_c}{h_c-l_c}$$
$$\frac{(d_c-b)-(l_c-b)}{(h_c-b)-(l_c-b)}=z_c$$

Setting $b=\log_{10}k_c$ shows how the shift cancels in both numerator and denominator. More generally, any common affine transformation of the density axis with positive slope cancels, provided the image and references are in the same domain and remain unclipped. Additive errors such as flare fall outside this case.

### 3.2 Off-diagonal residual

For a transform $M$, removing the diagonal gains $K$ on the right leaves a residual matrix $R=MK^{-1}$ with ones on the diagonal and non-zero cross terms. The following numerical example omits white-point adaptation. It illustrates the factorisation only and cannot serve as the output ICC transform.

$$M=\begin{pmatrix}1.7313&-0.6040&-0.0801\\-0.1316&1.1348&-0.0087\\-0.0246&-0.1258&1.0656\end{pmatrix}$$
$$R\approx\begin{pmatrix}1&-0.5323&-0.0752\\-0.0760&1&-0.0082\\-0.0142&-0.1109&1\end{pmatrix}$$

With $K_{ii}=M_{ii}$, the green-to-red coefficient is still about −0.53. For the transmittance transform $T'=MT$, the entries of the density Jacobian are

$$\frac{\partial d'_i}{\partial d_j}=\frac{M_{ij}T_j}{\sum_k M_{ik}T_k}$$

Because the cross derivatives depend on the colour of the pixel, fitting a slope and intercept to each channel independently cannot generally cancel them. The greys may be neutral while saturated colours are still inaccurate. Nor do the row sums give a percentage colour cast for the finished photograph.

### 3.3 ColorChecker 24 and FilmSystemProfile

The chart must be photographed on film because the equivalent primaries describe the combined response of the scene, emulsion, processing, light panel, lens and detector. Camera dark and open-gate frames or scanner IT8 calibration characterise capture alone and cannot isolate the emulsion response. Revalidate the fit whenever the stock, process or rig changes.

The six-parameter model fits three pairs of $x,y$ coordinates at D60 to construct a linear transform to AP1. The solver rejects singular matrices and candidates whose 1-norm condition number exceeds 15. The ten-parameter fit adds four coefficients in the chroma basis defined in section 5. The Path A lamp separation matrix stays fixed throughout the fit.

Each trial transforms the linear patch values and computes their density $x$. For the training neutrals, the solver fits a temporary affine function to the logarithms of the target ACEScg components $y$. Valid slopes are positive and lie between 0.1 and 10.

$$a=\frac{n\sum xy-\sum x\sum y}{n\sum x^2-(\sum x)^2}$$
$$b=\frac{\sum y-a\sum x}{n}$$

The optimiser predicts patch colours with the same inversion operator used for photographs and measures ΔE₀₀ in Lab. In the data term below, neutral patches carry a weight of 1.5 and the others a weight of 1. Additional penalties apply to excessive shifts in primaries or matrix coefficients, samples that require blending and poorly conditioned transforms.

$$L=\frac{\sum_i w_i(\Delta E_{00,i})^2}{\sum_i w_i}$$

With two independent chart exposures, the solver trains on all 24 patches of the first, then freezes the neutral fit and exposure before testing all 24 patches of the second. With one chart it trains on 18 patches and reserves six for validation. The report keeps those held-out predictions even though the final parameters are refitted on all 24 patches. Compare the mean errors for the baseline, training and validation sets, along with the maximum validation error, mean neutral error and individual patch errors. `FilmSystemProfile` stores the system parameters and validation report. Each roll still needs its own endpoint measurements because the chart endpoints are temporary.

## 4. Cineon density-domain inversion

### 4.1 Film base and six absolute endpoints

Even an unexposed colour negative absorbs light in its support, fog and masking dyes. A typical orange C-41 base transmits more red than blue, so $T_R>T_G>T_B$ corresponds to $d_R < d_G < d_B$. For example, the three densities might read 0.09, 0.29 and 0.54 D. The order is a useful diagnostic, though the values vary with the film and capture conditions.

In normal negative inversion, full transmission defines zero density. `TBase` is fixed at unity, though legacy projects and specialised calibrations can still read the field. In each channel, base transmittance $B_c$ sets the black endpoint $l_c=D_{\min,c}$. Together with the highlight endpoint $h_c=D_{\max,c}$, this gives six absolute densities across the three channels. For samples above the numerical floor, the old division in transmittance and the current subtraction in density are exactly equivalent.

$$l_c=-\log_{10}B_c$$
$$-\log_{10}(T_c/B_c)=d_c-l_c$$

Shifting the highlight endpoint to $h_c-l_c$ as well leaves both the density span and the normalised sample position unchanged. Dividing by the current base again would correct for it twice.

### 4.2 Numerical floor and monochrome luminance

$$d_c=-\log_{10}(\max(T_c,10^{-4}))$$

The floor limits the encoded density to 4 D. Using the measured highlight as the limit would clip detail beyond that endpoint too early. Each channel has a 65,536-entry lookup table that covers the entire 16-bit grid exactly at native sample points. For corrected values above 1, the app evaluates the logarithm directly. With B&W negatives, it first combines the channels into luminance as shown below, then takes the logarithm and uses one pair of endpoints for all three channels.

$$T_Y=0.2126T_R+0.7152T_G+0.0722T_B$$

The sum here weights transmittances in linear light. Averaging densities instead would give the equivalent of a geometric mean of transmittances.

### 4.3 Highlight proxy and confidence

Without a sensitometric wedge, the scene can only provide an estimate of the highlight endpoint. The estimator may temporarily work in densities relative to the base. It excludes the panel, perforations, contaminated edges and samples the source codes cannot resolve. It also rejects pixels with a mean density of at least 3 D or any channel at 4 D or above. After ranking by mean density across channels and filtering out isolated spikes and anomalous plateaux, it takes roughly the densest 0.1% of pixels. Each channel mean comes from that same set.

Each frame therefore contributes a candidate $r_i$ whose three values come from the same locations. Its weight $w_i$ depends on the number of valid pixels, the support in the high-density tail, any protective fallback and the risk of quantisation. For $n$ valid pixels and $m$ pixels in the tail, the initial quality weight is

$$w_0=\min(1,\sqrt{n/10000})\min(1,\sqrt{m/32})$$

A protective fallback multiplies the weight by 0.55. Quantisation risk reduces it further according to the fraction of resolvable samples, and the final weight is limited to the range 0.05 to 1. With fewer than three candidates, the estimate comes from the frame with the highest sum of channel densities. Otherwise the estimator selects a quality-weighted medoid in log chroma space.

$$p_i=(\ln(r_{iR}/r_{iG}),\ln(r_{iB}/r_{iG}))$$
$$J_i=\frac{\sum_j w_j\Vert p_i-p_j\Vert_2}{\sqrt{w_i}}$$

The selected frame is the actual candidate with the smallest $J_i$. Its own weight enters the denominator, making a low-quality frame less likely to be selected even near the centre. The total weight and the Kish effective sample size together limit the amount of independent evidence.

$$N_K=\frac{(\sum_i w_i)^2}{\sum_i w_i^2}$$
$$N=\max(1,\min(\sum_i w_i,N_K))$$
$$P=95+5\exp(-(N-1)/5)$$

One frame gives P100. As independent evidence accumulates, the percentile approaches P95. The estimator interpolates between weight midpoints at ordinary sample spacings but avoids crossing isolated large gaps. Broad-spectrum input protects individual channel extremes by default, while decoupled Path A defaults to candidates from shared pixel locations alone. The channel percentiles $u_c$ set a single scale factor, preserving the channel ratios of the medoid $r$.

$$r'=r\max(1,\max_c(u_c/r_c))$$

The estimator converts the result back to absolute endpoints and reports confidence based on candidate count, quality, chroma dispersion and risk. A robust percentile may leave out an exceptionally dense frame, which you can calibrate separately. Readings close to the 3 D limit can also indicate clipped scanner blacks. Check the original code values before deciding whether to rescan.

### 4.4 Endpoints and grey card

Negative code values increase with density. For a grey card of density $g_c$, fixing the base and assigning code 470 to the card defines a straight line through two points. Solving for the highlight endpoint gives

$$\frac{g_c-l_c}{h_c-l_c}=\frac{470-95}{1023-95}$$
$$h_c=l_c+\frac{928}{375}(g_c-l_c)$$

Grey-card and highlight samples both determine the same $h_c$. Manual cast correction and Deep-WB also estimate endpoints, so a later measurement can replace an earlier one. If the grey-card density is too close to the base, even a small amount of noise can make the slope unreliable.

### 4.5 Affine inversion and channel slopes

On the nearly straight portion of the characteristic curve, the emulsion response to exposure $H$ is $d_c=l_c+\gamma_c\log_{10}(H/H_0)$. Each layer has its own contrast, so recovering log exposure requires a separate inverse slope for each layer. Two-point calibration estimates these factors from the usable density spans on the roll. A printed chart alone cannot determine absolute emulsion gamma because the paper contributes its own contrast.

The output density span is $W=1.856$, with $h_c>l_c$. The implementation sets a lower bound of $10^{-6}$ D on the denominator. For a valid span, the two endpoints uniquely determine the slope and intercept of each channel.

$$S_c=\frac{W}{h_c-l_c},\quad b_c=-W-S_cl_c$$
$$a_c=S_cd_c+b_c=W(z_c-1)$$

Substituting the black and highlight endpoints gives $-W$ and 0 respectively. The common part of the three slopes sets the span, while their differences control highlight colour. For the intercepts, the common part sets the black level and the differences control shadow colour. This accounts for all six degrees of freedom. The prepared film still carries a non-zero base value because black subtraction happens later, during scene reconstruction.

### 4.6 ECN-2 and process changes

ECN-2 motion-picture negatives can differ from C-41 negatives in masking, dyes and development contrast. For stocks with rem-jet backing, processing removes the backing. Avoid any residue when sampling either endpoint. After cross-processing, remeasure both endpoints and repeat the chart exposure and validation if necessary. A fixed exposure correction in stops won’t account for these differences. Printer lights and print stock response determine the look, with no assumption of 2383 during calibration.

## 5. Path A precision and Status M

### 5.1 Two layers of crosstalk

The lamp references measure linear crosstalk between the lamps and the sensor. Even after separation, overlapping dye absorption bands, orange masking and detector mismatch can still shift chroma. For dye amounts $u_j$ in the three layers and spectral densities $k_j(\lambda)$ for the individual layers, film transmittance is

$$\tau(\lambda)=10^{-\sum_j u_j k_j(\lambda)}$$

Substituting this expression into the integral in section 1 and taking the negative logarithm shows why effective mixing varies with dye concentration. Narrower lamp spectra can reduce the effect without guaranteeing agreement with silver-halide paper or a standard densitometer.

### 5.2 Neutral-preserving chroma matrix

With $e=(1,1,1)^T$, the projection $P=I-ee^T/3$ subtracts the channel mean. In the remaining chroma plane, the orthogonal yellow–blue and red–green axes form the two columns of the basis matrix.

$$u=(1,1,-2)^T/\sqrt{6},\quad w=(1,-1,0)^T/\sqrt{2}$$
$$Q=[u\mid w],\quad QQ^T=P$$
$$D=e\bar a+QFQ^Ta,\quad \bar a=e^Ta/3$$

The input $a$ must be density normalised to the endpoints. Compressing chroma in raw density would also compress the orange mask and the differences in layer slopes, moving both neutral endpoints. After normalisation, $Q^Te=0$ keeps the grey axis fixed. The four additional parameters in the ten-parameter chart model are the entries of the two-by-two matrix $F$.

### 5.3 Six-frame chroma compensation

The estimator samples up to six frames evenly across the roll. For each frame it measures the standard deviation of density along both axes before and after separation. Taking the ratio within each frame keeps differences in average scene colour out of the estimate of within-scene variation. For each reliable axis, the amplification and signal weight are

$$A_i=\min(4,\max(1,\sigma_{after}/\sigma_{before}))$$
$$w_i=\min(1,\max(0.01,\sigma_{before}/0.01))$$

The weight reaches its maximum at 0.01 D. Each axis uses its own weighted median amplification, or unity if no frame reaches 0.003 D on that axis. Placing the reciprocals of the two amplifications on the diagonal of $F$ reduces only the chroma that separation amplified. The older method divides each channel separately and removes the mean again. Only one correction applies. The system chroma matrix takes precedence over Path A compensation, which in turn takes precedence over the optional C-41 direction matrix.

### 5.4 Direction, strength and standard density

After projection to $PMP$, the Frobenius norm gives the strength of a correction. The inner product of two normalised matrices gives the cosine of the angle between them. Among the 18 measured matrices in `C41Crosstalk`, a common direction explains 99.01% of the variance. The minimum cosine is 0.9798, yet strengths range from 0.99 to 1.89. These figures describe that sample and cannot directly calibrate a new rig.

Status M specifies the spectral response of a measuring system. RGB LEDs supply emission spectra. Even when peak wavelengths agree, bandwidth, detector response and the local slope of dye absorption can change the integral. Establishing standard density requires a known reference wedge and matching measurement conditions. Chart ΔE₀₀ tests colour prediction only for the system measured.

## 6. DiV3 v7 rendering and delivery

### 6.1 Shared film preparation and the six signals

Let $a$ denote the density from section 4 and $D$ the result after the optional chroma compensation in section 5. Each code step represents 0.002 D. The 928 steps from 95 to 1023 therefore span $W=928\times0.002=1.856$. Taking code 1023 as the point where the exponent is zero gives

$$C=1023+500D,\quad v=10^D$$
$$v_{95}=10^{-1.856},\quad v_{1023}=1$$

After correction, inversion and geometry, Stage 1 caches exponential printing density in `PreparedFilmFrame` along with the mask for sprocket holes and layout fill. Here unity corresponds to the upper print code. Scene diffuse white falls at code 685. Changes to the source file, flat, repairs, calibration or geometry require fresh preparation. Switching workflows can reuse the cache because finishing operates on a copy.

| Signal | Meaning |
|---|---|
| `PreparedFilm` | Exponential printing density $v$ with separate fill mask. |
| `CineonPrintingDensity` | Signed floating code $q/1023$ for print LUT or log TIFF. |
| `ReconstructedSceneLinear` | Black-subtracted positive scene light $E$, unity at 685. |
| `PaperReflectance` | Linear paper reflectance for SDR encoding. |
| `DisplayEncoded` | Finished SDR encoded by the target profile's transfer curve. |
| `ExtendedLinear` | Extended linear sRGB retains super-whites and negative out-of-gamut values until the target limits apply. |

`EffectiveFrameParameters` selects the active settings for full frames, regional previews, render recipes and exports. Each mode has its own `FinishAdjustments`. The project saves inactive settings but excludes them from the current render fingerprint. Older projects follow their version’s pipeline. The historical upper endpoint of 1032 belongs to v1/v2 and does not enter these DiV3 equations.

### 6.2 Standard and analytic rendering

#### Scene-linear reconstruction

With a response gamma of 0.6 in `Modern`, each code step corresponds to a log exposure increment of $0.002/0.6=1/300$. The linear value at code 95 sets the black floor, and code 685 defines unit white.

$$b=10^{-590/300},\quad X(C)=10^{(C-685)/300}$$
$$E(C)=\max(0,\frac{X(C)-b}{1-b})$$

Substituting $C=1023+500\log_{10}v$ gives $X=10^{338/300}v^{5/3}$ directly. Codes 95, 470, 685 and 1023 correspond to scene-linear values of approximately 0, 0.183, 1 and 13.5217 respectively. Values above white survive until rendering. White-balance gains $g_c$ and the exposure multiplier act on the reconstructed linear light.

$$x_c=E_c g_c 2^{EV}$$

#### Toe and shoulder

For $0\le x<0.05$, the toe follows $T(x)=0.05(x/0.05)^{1.3}$. Elsewhere, $T(x)=x$. For the shoulder, let $y=T(x)$ with a fixed knee at $k=0.5$. The asymptote $H$ is 1 for SDR and the target highlight headroom for HDR. When $y\le k$, the output remains $y$. Above the knee, setting $t=y-k$ gives

$$R_H(y)=k+\frac{(H-k)t}{t+H-k}$$

The shoulder joins the curve with slope 1 at the knee. For a given input, SDR and HDR results are bit-identical up to and including the knee. Above it, the response increases monotonically towards $H$. Unit diffuse white, for example, maps to 0.75 through the SDR shoulder, or about 0.881 in encoded sRGB. These values describe the shoulder alone and can change with later adjustments.

#### Display-referred Stage 2

This stage combines several operations in a fixed order. Levels and a smooth S-shaped contrast curve precede the joint shadow and highlight adjustment. Curves, three-zone colour balance, saturation and vibrance follow, with gamut or range limits applied last. Each workflow enables only the operations it supports. Standard has already applied white balance and exposure in linear light, so it skips them here.

The internal contrast coefficient $a$ controls the following curve on the unit interval. Beyond either endpoint, the curve continues along the tangent at that end.

$$f(x)=x+ax(1-x)(2x-1)$$

The smoothing function $S(u)=u^2(3-2u)$ takes $u$ clamped to the unit interval. Both shadow and highlight weights depend on the same normalised perceptual brightness $t$ before adjustment. The shadow weight falls to zero at 0.70 and the highlight weight starts rising at 0.30. The calculation uses bounded slider values $s,h$ and clamps the result to the unit interval.

$$w_s=1-S(t/0.7),\quad w_h=S((t-0.3)/0.7)$$
$$t'=t+0.85t(1-t)(sw_s+hw_h)$$

In hue-preserving mode, the master curve scales all channels by the change in luminance before the individual channel curves apply. Colour balance blends shifts using smooth weights for shadows, midtones and highlights. Saturation scales the distance from the luma axis, while OKLCh Vibrance weights the adjustment by chroma and skin hue in D65 OKLab. Out-of-range SDR colours can move towards grey at the same luminance. HDR retains the extended range until the peak limit applies.

In the D-036 HDR calculation, diffuse white enters the extended sRGB curve at 1. Levels remain anchored at 0 and 1 and contrast pivots at 0.5. Shadows, highlights and curves cover the full span from zero to the encoded highlight limit. Dividing by headroom before applying all the adjustments would shift middle grey.

#### SDR gamut mapping

When output conversion uses desaturation, it first clamps linear luminance $Y$ in the target space to the unit interval. For each target RGB component $c$, the difference from grey is $d_c=c-Y$. The mapping uses the largest common scale that brings all three components inside the RGB cube.

$$c'=Y+t d_c,\quad t=\min(1,t_R,t_G,t_B)$$

For $d_c>10^{-9}$, the upper bound gives $t_c=(1-Y)/d_c$. For $d_c<-10^{-9}$, the lower bound gives $t_c=-Y/d_c$. Otherwise $t_c=1$. This leaves in-gamut pixels unchanged and preserves luminance whenever the original luminance is in range. Extended linear output can retain out-of-range components for later processing.

### 6.3 The two Cinema DI imaging paths

#### Forward and inverse printer grading

In `CinemaDi`, node 01 supplies the calibrated negative, node 02 grades it before the LUT, node 03 renders the image and node 04 applies the final trim. A positive, finite $v$ at node 01 determines the original code. Each stop spans $300\log_{10}2$ codes and each printer point spans 7.5 codes. Let $P_c$ denote the printer points for a channel and $EV$ the print exposure.

$$C=1023+500\log_{10}(v)$$
$$s_c=90.3089987\cdot EV+7.5\cdot P_c$$
$$q_c=470+2^{PrintContrast}(C+s_c-470)$$

On the grading console this works out to about 12 printer points per stop. Recovering the original code requires undoing the contrast adjustment before subtracting the offset.

$$C=470+(q_c-470)2^{-PrintContrast}-s_c$$

Both imaging paths share this grade. Floating-point handoffs retain negative codes and values above 1023. The limits `DOMAIN_MIN` and `DOMAIN_MAX` apply to the input only when sampling the LUT.

#### Digital Cinema and ACES 2

The ACES adapter assigns code 470 a scene-linear value of exactly 0.18. Using $b,X$ from section 6.2, the scene-linear value for each channel is

$$E_A(q)=0.18\frac{\max(0,X(q)-b)}{X(470)-b}$$

The `working_acescg_v1` adapter converts linear ACEScg directly from AP1 to AP0. The legacy identifier `density_proxy_709_v1` selects the same adapter. The ACES 2 Output Transform computes lightness, chroma and gamut compression in double precision. It locates an initial interpolation interval using integer hue, then refines the interval against the actual, unevenly spaced hue nodes.

- **Modern Display**　A bisection search along the neutral axis of the 100-nit Rec.709 output transform finds a fixed AP0 scene gain that places code 470 near 0.183 linear SDR luminance. HDR reuses this gain with 203 nits as relative white. The transform sets its relative peak to 100 times the target headroom.
- **Cinema Reference**　Unit scene gain puts code 470 near 0.10 SDR luminance. HDR uses the actual target peak and an absolute white of 100 nits, then scales by $100/203$ on conversion to the shared carrier. Both display choices leave the grade intact.

Classic DRT retains analytic rendering. If a creative LUT is active, the app blends its result in the display domain using the confirmed input and output encodings and the selected strength. SDR expects Rec.709 or sRGB input, while HDR expects BT.2020 PQ. A mismatch in dynamic range bypasses the LUT.

#### Film Print and tetrahedral interpolation

Film Print takes full-range Cineon printing density $q/1023$ directly, labelled `G/1023` in the print pack. The built-in tables use a 33³ grid with the red index varying fastest. The six possible orderings of the fractional coordinates divide each cell into six tetrahedra. For $r\ge g\ge b$, interpolation between the four vertices gives

$$U=(1-r)V_{000}+(r-g)V_{100}$$
$$V=U+(g-b)V_{110}+bV_{111}$$

The other five orderings use the corresponding permutations of the axes. Each of the eight built-in MIT-licensed recipes generated by `spectral_film_lut` contains an SDR table and an HDR table. The project records the revision and the SHA-256 digest of each table.

| Stock | Revision 1 APD offset |
|---|---|
| Kodak VISION 2383 | −0.027281, −0.033963, −0.070216 |
| Kodak VISION Premier 2393 | −0.034909, −0.047289, −0.045014 |
| Fujifilm Eterna-CP 3513DI | −0.045353, −0.054063, −0.103298 |
| Fujifilm Eterna-CP 3523XD | −0.040351, −0.045896, −0.051559 |
| Kodak 2302 B&W Release Print | 0.116952 |
| Kodak 5383 | −0.045904, −0.049077, −0.079061 |
| Kodak 5384 | −0.050099, −0.047916, −0.065168 |
| Kodak EXR 5386 | −0.029879, −0.025312, −0.077568 |

The seven colour recipes start from the LAD reference at code 470, with 0.002 APD per code step. Bradford adaptation brings projection white to D65, followed by normalisation of code 1023 to $Y=1$. A least-squares fit finds each stock’s `apdOffset` so that the XYZ values at 470 approach $0.165$ times the XYZ values of D65 white. An equal-density print with the same mean APD balances chromaticity while preserving the normalised luminance. For 2302, the green channel supplies scalar transmittance. A joint fit of offset and slope targets luminances of 0.165 at 470 and 0.72 at 685.

SDR keeps the print’s physical shoulder and uses Rec.709 gamma 2.4. Above code 685, HDR adds a smooth quadratic extension in the logarithm of relative negative luminance, up to two stops for colour and one for 2302. Highlights roll off from 203 nits towards a ceiling of 1000 nits before BT.2020 ST 2084 PQ encoding. Individual tables may peak below that ceiling. For a lower output peak, compression applies above 203 nits.

Check both the input and output encodings of an external `.cube`. Conversion from `Rec709`, `DciP3` or `Srgb` to the target profile uses each encoding’s own white point and curve. For `Rec2020Pq`, the decoder recovers absolute luminance and normalises it to 203 nits, preserving the original shoulder. Deriving SDR from a PQ-only table requires confirmation.

For SDR-only prints, the HDR extension follows D-034 in using a single scale factor for all channels. Under D-038, DiV3 decodes the same graded codes and measures luminance after the toe but before the shoulder.

$$Y=0.2126R+0.7152G+0.0722B$$
$$g=\max(1,R_H(Y)/R_1(Y))$$

If the denominator is at most $10^{-6}$, the gain defaults to 1. Multiplying all three linear print channels in the carrier by $g$ preserves their ratios. The gain remains 1 for $Y\le0.5$. Even a monotonic analytic gain cannot guarantee monotonic final luminance at the boundaries of an arbitrary LUT.

### 6.4 Darkroom optical model

#### Unified enlarger exposure vector

`Darkroom` records the enlarger head settings as a vector of three log exposures $u$. For the additive RGB LED head, each channel setting $s_c$ measures stops relative to a 10-second exposure.

$$u_c=s_c\log_{10}2,\quad t_c=10\cdot2^{s_c}$$

The dichroic YMC filters absorb blue, green and red light respectively. Arranging the cyan, magenta and yellow CC values in RGB channel order and dividing by 100 gives $f=(C,M,Y)/100$. Longer exposure can compensate for density common to all three filters, so the model subtracts the mean filter density and uses $s$ for the overall exposure in stops.

$$u_c=s\log_{10}2-(f_c-\bar f)$$

In the reverse conversion, $\bar u/\log_{10}2$ gives the overall exposure in stops and $100(\bar u-u_c)$ gives the equivalent subtractive filtration. Both heads describe the same exposure vector. With either head, a longer exposure gives the paper more light and produces a darker print.

#### Pre-paper contrast, flash and H&D curves

Projecting the negative onto paper gives a log exposure of $h_c=-\log_{10}(\max(v_c,10^{-4}))$. Code 470 corresponds to $(1023-470)0.002=1.106$, which serves as the pivot for pre-paper contrast $K$. The model then adds the enlarger offset and the zero point $z_c$ of each curve.

$$p_c=1.106+K(h_c-1.106)+u_c+z_c$$

The unflashed curve uses a reflectance of 0.18 to set its zero point. Below saturation, the pre-flash adds exposure in linear light with coefficient $0\le\alpha\le0.1$. The reference exposure $H_t$ is the linear exposure that raises paper density by 0.04 D above its minimum.

$$p'_c=\log_{10}(10^{p_c}+\alpha H_t)$$

With $L=\log_{10}65536$, the lookup coordinate $x=1-p'_c/L$ is clamped to the unit interval. Combining the measured master and channel curves into $F_c$ gives a table from which the model obtains paper density and then reflectance.

$$d_{p,c}=L(1-F_c(x)),\quad \rho_c=10^{-d_{p,c}}$$

The six colour papers are Kodak Endura Premier, Portra Endura, Supra Endura, Ultra Endura, Ektacolor Edge and Neutral RA-4. The neutral reference rescales the Endura Premier green curve to a glossy paper density range of 0.01 to 2.40 D. The seventh paper, Ilford MGFB, has separate curves for grades 00, 0, 1, 2, 3, 4 and 5. The model represents 00 internally as −1. For a fractional grade, it sets the zero point of each neighbouring curve independently before interpolating in density.

$$d_p=(1-t)d_n+td_{n+1},\quad 0\le t\le1$$

A matte finish lifts deep blacks. The effect diminishes as reflectance rises and disappears at paper white. For B&W paper, the choice of neutral, warm or selenium toning produces a tint that varies with $\rho(1-\rho/\rho_{white})$.

#### Paper black and metering

Paper Proof preserves the paper’s own black level. Display Balanced compensates in linear sRGB before the output matrix, using paper black luminance $B$, pixel luminance $Y$ and a pivot of 0.18. A valid black level lies between zero and the pivot. Luminance at or below paper black maps to zero, while values at or above the pivot pass through unchanged. The transition between them follows

$$t=\frac{Y-B}{0.18-B},\quad q=\max(0,Y-B(1-t)^2)$$
$$r=\min(1,q/0.001)$$
$$RGB'=RGB\frac{qr(2-r)}{Y}$$

Metering takes place before black-point compensation. The target for the grey card is 0.18 reflectance. The target shadow density is a fraction $f$ of the selected paper’s maximum density, with a default of 0.95. Let $e_g,e_s$ be the required relative log exposures for grey and shadow and $h_g,h_s$ the measured values. These two points determine the contrast required in each channel and the exposure offset that holds grey at its target.

$$K_c=\frac{e_s-e_g}{h_s-h_g}$$
$$u_c=e_g-1.106-K(h_g-1.106)$$

The solver rejects reversed grey and shadow samples or excessively noisy measurements. For MGFB it searches by default from soft to hard in half-grade steps until it finds a fit. For fixed grades or colour paper it increases K only with permission, subject to the needs of the most demanding channel and the configured limit. Test strips, grade proofs and the ring-around all use the same prepared negative. The paper workflow has its own finishing adjustments and delivers a reflective SDR print.

### 6.5 HDR, file handoffs, display and processing

#### Matched Base v2 and gain maps

A standalone SDR render can have its own tone and chromaticity. In an adaptive file, the SDR base also has to match the HDR master. For Digital Cinema, the creative branch and native PQ prints, Matched Base v2 maps the master into the base gamut, removes negative components and preserves the resulting chromaticity. Let $m$ be the resulting linear RGB triple, $Y_h$ its luminance and $Y_s$ the linear luminance of the independent SDR template.

$$a=\min(1,\max(0,Y_s)/Y_h)$$
$$B=\frac{am}{\max(1,\max_c(am_c))}$$

The base is zero when $Y_h\le10^{-10}$. Its luminance is bounded by $\min(Y_s,Y_h)$. Scaling all channels by the same factor, at most 1, avoids hue shifts from clipping them individually. An explicit SDR export still uses the independent reference. Gain is expressed as a base-2 logarithm. With linear offsets, the gain and reconstruction equations for one channel are

$$G=\log_2\frac{H+o_h}{B+o_s}$$
$$H=(B+o_s)2^G-o_h$$

A gain-map JPEG carries both ISO 21496-1 and XMP `hdrgm` metadata. Ordinary viewers display the primary SDR image. Adaptive HDR HEIC pairs an SDR image with an ISO gain map for HDR reconstruction. Single-layer 10-bit HEIC encodes BT.2020 PQ directly and needs no gain map.

#### Scientific and DI handoffs

- **Scene-linear positive DNG 1.4**　DiV3 reconstructs $E$ from the prepared negative and writes 32-bit floating-point `LinearRaw`. The file stores samples as $E/16$, sets `BaselineExposure` to +4 EV and includes `OR_LINEAR_POSITIVE=1` in the description. Since $2^4=16$, a reader that applies the tag has already restored the scale. Don’t add another four stops in that case. The signal excludes creative white balance, the shoulder and any print stock or paper look.
- **Cineon printing-density log TIFF**　The base version stores $C/1023$ and the Cinema DI graded version stores $q/1023$, both as 32-bit floats that retain out-of-range codes. Neither includes an ICC profile, node 03 imaging or node 04 trim. Read the file as full-range printing density.
- **Scene-linear ACEScg TIFF**　Slides and legacy v2 projects deliver scene-linear light as 32-bit floats with an embedded ICC profile. A finished 16-bit linear DNG already includes the display look, and a finished floating-point HDR TIFF has also been rendered. Floating-point precision alone cannot identify the processing stage.

#### Screen presentation and the monitor transform

Rendered pixels carry their profile identity and processing record. Each display surface applies the monitor transform once. Exports and histograms both read the signal before that transform.

| Path | How the image reaches the display |
|---|---|
| Windows Advanced Color | DWM receives FP16 scRGB with a scale of 1.0 for WCG or `SdrWhiteNits/80` for HDR. |
| Windows legacy SDR | LittleCMS converts to the current monitor ICC exactly once. |
| macOS | Metal presents through FP16 `CAMetalLayer` when available. |
| Linux | The display falls back to SDR. |

D-028 highlight soft-proofing applies only when the target calls for more headroom than the display offers and the display still has some room above white. For a pixel whose largest component exceeds white at 1, it rolls that component smoothly towards the display peak and scales the other components by the same factor. The slope at white is 1. With no headroom, the display clips. The project peak, rendered frame, histogram and exports stay unchanged.

#### Memory and film data held on the GPU

The Auto, Low memory and High performance settings of `MemoryProfile` govern caching, background prewarming and concurrency. Available memory limits how much work can run at once. Releasing caches keeps current edits and undo history. The GPU checks the working set, temporary buffers and readback space against a separate device memory budget.

Windows D3D11 and macOS Metal share kernels for resizing, luminance sharpening and print LUT cubes. DiV3 uses an immutable film identifier to reuse uploads. Each session caches up to two uploads and evicts the least recently used one first. Standard rendering and eligible colour papers can run the finishing calculation in one GPU dispatch on the resident data. After readback, both use the shared Stage 2 operations, range limits, fill and recipe generation. The host can recompute sensitive pixels near the toe or a quantisation boundary.

For colour paper in Paper Proof with $K=1$, ABI v1 passes 37 floating-point values. With Display Balanced or $K\ne1$, ABI v2 also passes the appearance mode, media black, pivot, smoothing width and K. If an older library lacks v2, that operation runs on the CPU. The CPU also handles monochrome paper, pre-flash, matte finishes and non-uniform tables.

Auto groups operations by type and size and validates both cold and warm runs. For general kernels the tolerance combines an absolute term of $10^{-6}$ with a relative term of $2\times10^{-6}$. Print cubes require exact floating-point equality, while resident film allows an absolute error of at most $10^{-5}$. The GPU is selected only if the warm run is about 10% faster than the CPU. A busy device or insufficient resources can send a single operation back to the CPU. A device error or a failed consistency check disables that backend for the rest of the session.
